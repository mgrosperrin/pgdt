import { randomBytes } from 'node:crypto';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, posix } from 'node:path';
import * as vscode from 'vscode';
import { type Message, toArguments } from '../cli.ts';
import type { Connections } from '../connections.ts';
import type { Deployment, Plan, Report } from '../deployment.ts';
import { Cancelled, nameOf, type Pgdt, type Side } from '../pgdt.ts';
import { describeKinds, describeOptions, optionNames } from './options.ts';
import type { FromPage, SideName, State, ToPage } from './protocol.ts';
import { readSession, type SavedSide, writeSession } from './session.ts';
import { type Difference, firstSelection, type Item, type Risk, toItem } from './view.ts';

export const compareScheme = 'pgdt-compare';

interface Comparison {
  summary: { create: number; alter: number; rename: number; drop: number };
  differences: Difference[];
  unverifiable: (Message & { element: string })[];
}

interface Services {
  extension: vscode.Uri;
  pgdt: Pgdt;
  deployment: Deployment;
  connections: Connections;
  pickSide(title: string): Promise<Side | undefined>;
  /** After a change of a project. */
  onProjectChanged(): void;
}

/** One comparison: what the user chose, its result, and its page, which only shows it. */
export class ComparePanel implements vscode.Disposable {
  private static readonly open = new Map<string, ComparePanel>();
  private static count = 0;

  readonly state: State = { options: {}, notes: [] };
  differences: Difference[] = [];
  /** What the page says of an element, besides its Difference. */
  private readonly risks = new Map<string, Risk[]>();
  readonly selected = new Set<string>();
  private readonly key = String(++ComparePanel.count);
  private readonly sides: Partial<Record<SideName, Side>> = {};
  private excluded = new Set<string>();
  private running: AbortController | undefined;
  private isDisposed = false;
  /** Which result the editors of differences show: VS Code keeps the text of an address. */
  private generation = 0;

  /** The script of a Difference, for the editor of differences. */
  static provide(uri: vscode.Uri): string {
    const [, key, generation, id, side] = uri.path.split('/');
    const panel = ComparePanel.open.get(key!);
    const difference = String(panel?.generation) === generation ? panel?.differences.find(one => one.id === id) : undefined;
    return difference?.scripts?.[side === 'before' ? 'before' : 'after'] ?? '';
  }

  /** A result is about the old server, when the user changes or deletes its connection. */
  static onConnectionsChanged(): void {
    for (const panel of ComparePanel.open.values()) {
      for (const name of ['source', 'target'] as const) {
        const side = panel.sides[name];
        if (side?.type === 'connection') {
          const connection = panel.services.connections.find(side.connection.id);
          if (JSON.stringify(connection) !== JSON.stringify(side.connection)) {
            panel.running?.abort();
            panel.setSide(name, connection && { type: 'connection', connection });
          }
        }
      }
    }
  }

  constructor(private readonly services: Services, private readonly page: { post(message: ToPage): void }) {
    ComparePanel.open.set(this.key, this);
  }

  /** Opens a page for a new comparison. */
  static show(services: Services, sides: Partial<Record<SideName, Side>> = {}): ComparePanel {
    const { extension } = services;
    const view = vscode.window.createWebviewPanel('pgdt.compare', vscode.l10n.t('Schema Compare'), vscode.ViewColumn.Active, {
      enableScripts: true,
      // A selection of thousands would be lost with the tab in the background.
      retainContextWhenHidden: true,
      localResourceRoots: [vscode.Uri.joinPath(extension, 'dist'), vscode.Uri.joinPath(extension, 'resources')],
    });
    const panel = new ComparePanel(services, { post: message => panel.isDisposed || void view.webview.postMessage(message) });
    const file = (...path: string[]) => view.webview.asWebviewUri(vscode.Uri.joinPath(extension, ...path)).toString();
    const nonce = randomBytes(16).toString('base64');
    view.iconPath = vscode.Uri.joinPath(extension, 'resources', 'icon.png');
    view.webview.html = `<!DOCTYPE html><html lang="${vscode.env.language}"><head><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src ${view.webview.cspSource}; script-src 'nonce-${nonce}'; style-src-attr 'unsafe-inline'">
<link rel="stylesheet" href="${file('resources', 'compare.css')}"></head><body><script nonce="${nonce}" src="${file('dist', 'compare.js')}"></script></body></html>`;
    view.webview.onDidReceiveMessage((message: FromPage) => panel.receive(message));
    view.onDidDispose(() => panel.dispose());
    Object.assign(panel.sides, sides);
    panel.update();
    return panel;
  }

  dispose(): void {
    this.isDisposed = true;
    this.running?.abort();
    ComparePanel.open.delete(this.key);
  }

  /** Everything that the page can ask. */
  async receive(message: FromPage): Promise<void> {
    // What a run is about does not change before its end.
    if (this.running !== undefined && !['ready', 'cancel', 'open', 'save'].includes(message.type)) {
      this.update();
      return;
    }

    await this.services.pgdt.report(async () => {
      switch (message.type) {
        case 'ready': return this.start();
        case 'pick': return this.pick(message.side);
        case 'swap': return this.swap();
        case 'option': return this.setOption(message.name, message.value);
        case 'compare': return this.compare();
        case 'cancel': return this.running?.abort();
        case 'select': return this.select(message.ids, message.isSelected);
        case 'open': return this.openDifference(message.id);
        case 'script': return this.isReady ? this.work(vscode.l10n.t('Writing the script'), signal => this.services.deployment.script(this.plan(), signal)) : undefined;
        case 'publish': {
          if (this.isReady && this.sides.target?.type === 'connection' && await this.work(vscode.l10n.t('Publishing...'), signal => this.services.deployment.publish(this.plan(), signal))) {
            await this.compare();
          }

          return;
        }

        case 'updateProject': {
          if (this.isReady && await this.work(vscode.l10n.t('Changing the project...'), signal => this.updateProject(signal))) {
            await this.compare();
          }

          return;
        }

        case 'save': return this.save();
      }
    });
  }

  setSide(name: SideName, side: Side | undefined): void {
    this.sides[name] = side;
    this.clear();
  }

  /** Reads a file *.pgcompare.json. A connection that this computer does not have stays empty. */
  async load(file: vscode.Uri): Promise<boolean> {
    const session = readSession(new TextDecoder().decode(await vscode.workspace.fs.readFile(file)), optionNames);
    if (session === undefined) {
      return false;
    }

    const read = (side: SavedSide | undefined): Side | undefined => {
      if (side?.type === 'connection') {
        const connection = this.services.connections.named(side.name);
        return connection && { type: 'connection', connection };
      }

      return side && { type: side.type, uri: vscode.Uri.joinPath(file, '..', side.path) };
    };
    Object.assign(this.sides, { source: read(session.source), target: read(session.target) });
    this.state.options = session.options;
    this.excluded = new Set(session.excluded);
    this.clear();
    return true;
  }

  private start(): void {
    const { l10n } = vscode;
    this.page.post({
      type: 'start',
      kinds: describeKinds(),
      options: describeOptions(),
      labels: {
        source: l10n.t('Source: the wanted structure'), target: l10n.t('Target: what changes'), choose: l10n.t('Choose...'), swap: l10n.t('Exchange the source and the target'),
        options: l10n.t('Options'), optionsCompare: l10n.t('What to compare'), optionsDeploy: l10n.t('How to deploy'),
        compare: l10n.t('Compare'), cancel: l10n.t('Cancel'), script: l10n.t('Generate the Script'), publish: l10n.t('Publish...'), updateProject: l10n.t('Update the Project...'), save: l10n.t('Save...'),
        search: l10n.t('Search'), create: l10n.t('To create'), alter: l10n.t('To change'), rename: l10n.t('To rename'), drop: l10n.t('Only in the target'), onlyRisks: l10n.t('With a risk'),
        diff: l10n.t('Compare the scripts'), 'risk.dataLoss': l10n.t('Destroys data'), 'risk.privileges': l10n.t('Needs a right'), 'risk.refusal': l10n.t('Can be refused'), 'risk.unverifiable': l10n.t('Not verifiable'), 'risk.nonTransactional': l10n.t('Stays if a later step fails'),
      },
    });
    this.update();
    this.postItems();
  }

  private async pick(name: SideName): Promise<void> {
    const side = await this.services.pickSide(name === 'source' ? vscode.l10n.t('The wanted structure') : vscode.l10n.t('What changes'));
    if (side !== undefined) {
      this.setSide(name, side);
    }
  }

  private swap(): void {
    Object.assign(this.sides, { source: this.sides.target, target: this.sides.source });
    this.clear();
  }

  private setOption(name: string, value: string | boolean): void {
    if (!optionNames.includes(name)) {
      return;
    }

    const { [name]: _, ...others } = this.state.options;
    this.state.options = value === '' || value === false ? others : { ...others, [name]: value };
    if (describeOptions().find(option => option.name === name)?.scope === 'compare') {
      // The ids of the list could be wrong.
      this.clear();
    } else {
      this.update();
    }
  }

  private get isReady(): boolean {
    return this.sides.source !== undefined && this.sides.target !== undefined && this.selected.size > 0;
  }

  /** One thing at a time: the page shows it, and can cancel it. */
  private async work<T>(label: string, action: (signal: AbortSignal) => Promise<T>): Promise<T> {
    const running = this.running = new AbortController();
    this.state.busy = label;
    this.update();
    try {
      return await action(running.signal);
    } finally {
      this.running = undefined;
      this.state.busy = undefined;
      this.update();
    }
  }

  private async compare(): Promise<void> {
    const { source, target } = this.sides;
    if (source === undefined || target === undefined || this.running !== undefined || this.isDisposed) {
      return;
    }

    this.clear();
    try {
      await this.work(vscode.l10n.t('Comparing...'), signal => this.read(source, target, signal));
    } catch (error) {
      if (!(error instanceof Cancelled)) {
        this.state.error = (error as Error).message;
      }
    } finally {
      this.update();
      this.postItems();
    }
  }

  private async read(source: Side, target: Side, signal: AbortSignal): Promise<void> {
    const { args, passwords } = await this.services.pgdt.sides({ source, target });
    const { summary, differences, unverifiable } = this.services.pgdt.check(await this.services.pgdt.run<Comparison>(['compare', ...args, ...this.options('compare'), '--with-scripts'], passwords, signal, line => {
      this.state.busy = line;
      this.update();
    }));
    this.generation++;
    this.differences = differences;
    unverifiable.forEach(({ element, message }) => this.addRisk(element, 'unverifiable', message));
    firstSelection(this.items).filter(id => !this.excluded.has(id)).forEach(id => this.selected.add(id));
    this.state.notes = [
      differences.length === 0 ? vscode.l10n.t('Both sides have the same structure.')
        : vscode.l10n.t('To create: {0}. To change: {1}. To rename: {2}. Only in the target: {3}.', summary.create, summary.alter, summary.rename, summary.drop),
      ...unverifiable.slice(0, 5).map(({ message }) => message),
      ...(unverifiable.length > 5 ? [vscode.l10n.t('PGDT could not compare {0} values.', unverifiable.length)] : []),
    ];
    if (differences.length > 0 && target.type !== 'project') {
      this.state.busy = vscode.l10n.t('Looking for risks...');
      this.update();
      this.postItems();
      await this.assess(args, passwords, signal);
    }
  }

  /** Asks what a deployment of everything would do: only the plan knows what destroys data. */
  private async assess(args: string[], passwords: string[], signal: AbortSignal): Promise<void> {
    const { steps } = this.services.pgdt.check(await this.services.pgdt.run<Report>(['report', ...args, ...this.options('compare'), ...this.options('deploy'), '--drop-objects-not-in-source'], passwords, signal));
    for (const { element, message, dataLoss, nonTransactional } of steps) {
      if (element !== undefined && dataLoss !== undefined) {
        this.addRisk(element, 'dataLoss', dataLoss.message);
      }

      if (element !== undefined && nonTransactional) {
        this.addRisk(element, 'nonTransactional', message);
      }
    }
  }

  private addRisk(element: string, kind: string, text: string): void {
    this.risks.set(element, [...this.risks.get(element) ?? [], { kind, text }]);
  }

  private select(ids: string[], isSelected: boolean): void {
    const known = new Set(this.differences.map(({ id }) => id));
    ids.filter(id => known.has(id)).forEach(id => {
      if (isSelected) {
        this.selected.add(id);
        this.excluded.delete(id);
      } else {
        this.selected.delete(id);
        this.excluded.add(id);
      }
    });
  }

  private async openDifference(id: string): Promise<void> {
    const difference = this.differences.find(one => one.id === id);
    if (difference !== undefined) {
      const uri = (side: string) => vscode.Uri.from({ scheme: compareScheme, path: `/${this.key}/${this.generation}/${id}/${side}/${difference.element.replaceAll(/[/\\]/g, '_')}.sql` });
      const sides = [uri('before'), uri('after')];
      for (const side of sides) {
        await vscode.languages.setTextDocumentLanguage(await vscode.workspace.openTextDocument(side), 'pgdt-sql');
      }

      await vscode.commands.executeCommand('vscode.diff', ...sides, difference.message, { preview: true });
    }
  }

  private plan(): Plan {
    const drops = this.differences.some(({ id, kind }) => kind === 'drop' && this.selected.has(id));
    return {
      source: this.sides.source!, target: this.sides.target!, include: [...this.selected],
      // pgdt keeps what only the target has, unless someone asks: the user did, one by one.
      args: [...this.options('compare'), ...this.options('deploy'), ...(drops ? ['--drop-objects-not-in-source'] : [])],
    };
  }

  private async updateProject(signal: AbortSignal): Promise<boolean> {
    const { source, target } = this.sides;
    if (source === undefined || target?.type !== 'project') {
      return false;
    }

    const { pgdt } = this.services;
    const { args, passwords } = await pgdt.sides({ source });
    const folder = mkdtempSync(join(tmpdir(), 'pgdt-'));
    try {
      const selection = join(folder, 'selection.json');
      writeFileSync(selection, JSON.stringify({ schemaVersion: 1, include: [...this.selected] }));
      const all = ['update-project', '--project', target.uri.fsPath, ...args, ...this.options('compare'), '--selection-file', selection];
      const { files } = pgdt.check(await pgdt.run<{ files: { path: string; change: string }[] }>([...all, '--dry-run'], passwords, signal));
      if (files.length === 0) {
        void vscode.window.showInformationMessage(vscode.l10n.t('No file has to change.'));
        return false;
      }

      const update = vscode.l10n.t('Change the Files');
      // Nobody must miss a file that goes away.
      const [deleted, others] = [files.filter(({ change }) => change === 'delete'), files.filter(({ change }) => change !== 'delete')];
      const detail = [
        ...(deleted.length > 0 ? [vscode.l10n.t('Files to delete: {0}', deleted.length), ...deleted.map(({ path }) => `− ${path}`)] : []),
        ...others.slice(0, 15).map(({ path }) => path), ...(others.length > 15 ? ['…'] : []),
      ].join('\n');
      if (await vscode.window.showWarningMessage(vscode.l10n.t('Files of {0} to change: {1}', nameOf(target), files.length), { modal: true, detail }, update) !== update) {
        return false;
      }

      pgdt.check(await pgdt.run([...all, '--yes'], passwords));
      this.services.onProjectChanged();
      return true;
    } finally {
      rmSync(folder, { recursive: true, force: true });
    }
  }

  private async save(): Promise<void> {
    const file = await vscode.window.showSaveDialog({ filters: { [vscode.l10n.t('Comparisons of PGDT')]: ['pgcompare.json'] }, defaultUri: vscode.workspace.workspaceFolders?.[0]?.uri });
    if (file !== undefined) {
      const save = (side: Side | undefined): SavedSide | undefined => side === undefined ? undefined
        : side.type === 'connection' ? { type: 'connection', name: side.connection.name }
        : { type: side.type, path: posix.relative(posix.dirname(file.path), side.uri.path) };
      const text = writeSession({ source: save(this.sides.source), target: save(this.sides.target), options: this.state.options, excluded: [...this.excluded] });
      await vscode.workspace.fs.writeFile(file, new TextEncoder().encode(text));
    }
  }

  private options(scope: 'compare' | 'deploy'): string[] {
    const names = describeOptions().filter(option => option.scope === scope).map(({ name }) => name);
    return toArguments(Object.fromEntries(Object.entries(this.state.options).filter(([name]) => names.includes(name))));
  }

  /** The result is about something else now. */
  private clear(): void {
    this.differences = [];
    this.risks.clear();
    this.selected.clear();
    this.state.notes = [];
    this.state.error = undefined;
    this.update();
    this.postItems();
  }

  private update(): void {
    const { source, target } = this.sides;
    Object.assign(this.state, { source: source && nameOf(source), target: target && nameOf(target), targetType: target?.type });
    this.page.post({ type: 'state', state: { ...this.state } });
  }

  /** What the page shows. */
  get items(): Item[] {
    return this.differences.map(difference => toItem(difference, this.risks));
  }

  private postItems(): void {
    this.page.post({ type: 'items', items: this.items, selected: [...this.selected] });
  }
}
