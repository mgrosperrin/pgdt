import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import * as vscode from 'vscode';
import { type Catalog, fill, type Template, translate } from './catalog.ts';
import type { Documents } from './documents.ts';
import type { Explorer, FileNode, Files, Node } from './explorer.ts';
import { readScripts } from './package.ts';
import { addItem, includeOf } from './projects.ts';
import { languageId, type Server } from './server.ts';
import type { Target, Tasks } from './tasks.ts';

export const packageFileScheme = 'pgdt-file';

/** What a command gets: nothing from the palette, a node of a tree, or a file from the explorer of VS Code. */
type Place = Node | FileNode | vscode.Uri | undefined;

export class Commands {
  constructor(
    private readonly catalog: Catalog,
    private readonly server: Server,
    private readonly documents: Documents,
    private readonly tasks: Tasks,
    private readonly explorer: Explorer,
    private readonly files: Files,
  ) {}

  register(): vscode.Disposable[] {
    const commands: Record<string, (place?: Place) => unknown> = {
      newProject: () => this.newProject(),
      addItem: place => this.addItem(place),
      build: place => this.run(place, 'build'),
      rebuild: place => this.run(place, 'rebuild'),
      clean: place => this.run(place, 'clean'),
      addReference: place => this.addReference(place),
      openPackage: place => this.openPackage(place instanceof vscode.Uri ? place : undefined),
      restartServer: () => this.server.restart(),
      showOutput: () => this.server.output.show(),
      checkInstallation: () => this.checkInstallation(),
      refresh: async () => {
        await this.documents.find();
        this.explorer.refresh();
        this.files.refresh();
      },
      goToDefinition: place => this.goToDefinition(place),
      copyScript: place => this.copyScript(place),
      revealFile: place => this.revealFile(place),
    };
    return Object.entries(commands).map(([name, action]) => vscode.commands.registerCommand(`pgdt.${name}`, action));
  }

  private async newProject(): Promise<void> {
    const template = translate(this.catalog.templates.find(({ kind }) => kind === 'project')!, vscode.env.language);
    const values = await this.askValues(template);
    if (values === undefined) {
      return;
    }

    const parent = (await vscode.window.showOpenDialog({
      canSelectFiles: false,
      canSelectFolders: true,
      defaultUri: vscode.workspace.workspaceFolders?.[0]?.uri,
      title: vscode.l10n.t('The folder that will have the project {0}', values.name!),
      openLabel: vscode.l10n.t('Create Here'),
    }))?.[0];
    if (parent === undefined) {
      return;
    }

    const folder = vscode.Uri.joinPath(parent, values.name!.replaceAll(/[\\/:*?"<>|]/g, '_'));
    const created = await this.write(folder, template, values);
    if (created === undefined) {
      return;
    }

    if (vscode.workspace.getWorkspaceFolder(folder) !== undefined) {
      this.documents.add(created.find(uri => uri.path.endsWith('.pgproj'))!);
      return;
    }

    const open = vscode.l10n.t('Open the Folder');
    if (vscode.workspace.workspaceFolders === undefined || await vscode.window.showInformationMessage(vscode.l10n.t('The project {0} is ready.', values.name!), open) === open) {
      await vscode.commands.executeCommand('vscode.openFolder', folder);
    }
  }

  private async addItem(place: Place): Promise<void> {
    const project = await this.projectOf(place);
    if (project === undefined) {
      return;
    }

    const choice = await vscode.window.showQuickPick(
      this.catalog.templates.filter(({ kind }) => kind !== 'project').map(template => translate(template, vscode.env.language)).map(template => ({ label: template.name, detail: template.description, template })),
      { title: vscode.l10n.t('Add to {0}', vscode.workspace.asRelativePath(project)), matchOnDetail: true },
    );
    const values = choice && await this.askValues(choice.template, place !== undefined && 'type' in place && place.type === 'schema' ? { schema: place.schema.name! } : {});
    if (values === undefined) {
      return;
    }

    // In the folder that the user points at, or next to the open script.
    const active = vscode.window.activeTextEditor?.document.uri;
    const folder = place !== undefined && 'isFolder' in place ? place.uri
      : place === undefined && this.documents.projectOf(active) === project ? vscode.Uri.joinPath(active!, '..')
      : vscode.Uri.joinPath(project, '..');
    const [file] = await this.write(folder, choice!.template, values) ?? [];
    if (file !== undefined) {
      this.files.refresh();
      await vscode.window.showTextDocument(file);
    }
  }

  /** Asks the name, then each parameter. Escape stops everything. */
  private async askValues(template: Template, defaults: Record<string, string> = {}): Promise<Record<string, string> | undefined> {
    const values: Record<string, string> = {};
    const all = [{ name: 'name', description: vscode.l10n.t('The name'), default: template.defaultName, choices: undefined }, ...template.parameters];
    for (const [index, { name, description, default: value, choices }] of all.entries()) {
      const title = `${template.name} (${index + 1}/${all.length})`;
      const answer = choices === undefined
        ? await vscode.window.showInputBox({ title, prompt: description, value: defaults[name] ?? value, ignoreFocusOut: true, validateInput: text => text.trim() === '' ? vscode.l10n.t('Write something.') : undefined })
        : await vscode.window.showQuickPick([value, ...choices.filter(choice => choice !== value)], { title, placeHolder: description, ignoreFocusOut: true });
      if (answer === undefined) {
        return undefined;
      }

      values[name] = answer.trim();
    }

    return values;
  }

  /** Creates the files of a template, or none of them when one exists. */
  private async write(folder: vscode.Uri, template: Template, values: Record<string, string>): Promise<vscode.Uri[] | undefined> {
    const edit = new vscode.WorkspaceEdit();
    const uris: vscode.Uri[] = [];
    for (const [path, text] of fill(this.catalog, template, values)) {
      const uri = vscode.Uri.joinPath(folder, path);
      if (await exists(uri)) {
        void vscode.window.showErrorMessage(vscode.l10n.t('{0} exists already.', uri.fsPath));
        return undefined;
      }

      edit.createFile(uri, { contents: new TextEncoder().encode(text) });
      uris.push(uri);
    }

    return await vscode.workspace.applyEdit(edit) ? uris : undefined;
  }

  private async run(place: Place, target: Target): Promise<void> {
    const project = await this.projectOf(place);
    if (project !== undefined) {
      await vscode.workspace.saveAll(false);
      await vscode.tasks.executeTask(this.tasks.create(project, target));
    }
  }

  private async addReference(place: Place): Promise<void> {
    const project = await this.projectOf(place);
    if (project === undefined) {
      return;
    }

    const others = [...this.documents.projects.values()].filter(uri => uri !== project);
    const kind = (await vscode.window.showQuickPick([
      { id: 'package', label: vscode.l10n.t('A NuGet package'), detail: vscode.l10n.t('The other project has its own versions, on a feed.') },
      ...(others.length === 0 ? [] : [{ id: 'project', label: vscode.l10n.t('A project'), detail: vscode.l10n.t('Both projects are in this workspace.') }]),
      { id: 'file', label: vscode.l10n.t('A package file (.pgpac)'), detail: vscode.l10n.t('You only have the file.') },
    ], { title: vscode.l10n.t('Add a reference to {0}', vscode.workspace.asRelativePath(project)) }))?.id;
    if (kind === 'package') {
      await this.addPackage(project);
      return;
    }

    const target = kind === 'project' ? (await vscode.window.showQuickPick(others.map(uri => ({ label: vscode.workspace.asRelativePath(uri), uri }))))?.uri
      : kind === 'file' ? (await vscode.window.showOpenDialog({ filters: { [vscode.l10n.t('Packages of PGDT')]: ['pgpac'] } }))?.[0]
      : undefined;
    if (target === undefined) {
      return;
    }

    const document = await vscode.workspace.openTextDocument(project);
    const item = addItem(document.getText(), kind === 'project' ? 'ProjectReference' : 'ArtifactReference', includeOf(project.fsPath, target.fsPath));
    if (item === undefined) {
      void vscode.window.showErrorMessage(vscode.l10n.t('{0} is not a project that PGDT can change.', project.fsPath));
      return;
    }

    const edit = new vscode.WorkspaceEdit();
    edit.replace(project, new vscode.Range(document.positionAt(item.offset), document.positionAt(item.offset + item.length)), item.text);
    // Only the change of the user is saved, not one that they were making.
    const wasDirty = document.isDirty;
    if (await vscode.workspace.applyEdit(edit) && !wasDirty) {
      await document.save();
    }
  }

  private async addPackage(project: vscode.Uri): Promise<void> {
    const id = await vscode.window.showInputBox({
      prompt: vscode.l10n.t('The id of the NuGet package'),
      ignoreFocusOut: true,
      validateInput: text => /^\w+(?:[.-]\w+)*$/.test(text) ? undefined : vscode.l10n.t('This is not the id of a NuGet package.'),
    });
    const version = id && await vscode.window.showInputBox({
      prompt: vscode.l10n.t('The version. Empty: the last one'),
      ignoreFocusOut: true,
      validateInput: text => /^[\w.*+-]*$/.test(text) ? undefined : vscode.l10n.t('This is not a version.'),
    });
    if (id === undefined || version === undefined) {
      return;
    }

    const name = vscode.l10n.t('Add {0}', id);
    const execution = new vscode.ProcessExecution('dotnet', ['add', project.fsPath, 'package', id, ...(version === '' ? [] : ['--version', version])], { cwd: vscode.Uri.joinPath(project, '..').fsPath });
    await vscode.tasks.executeTask(new vscode.Task({ type: 'process' }, vscode.TaskScope.Workspace, name, 'pgdt', execution, ['$pgdt-project']));
  }

  /** Shows a script of a Package file. Nobody can change it. */
  private async openPackage(file?: vscode.Uri): Promise<void> {
    file ??= (await vscode.window.showOpenDialog({ filters: { [vscode.l10n.t('Packages of PGDT')]: ['pgpac'] } }))?.[0];
    if (file === undefined) {
      return;
    }

    let scripts: string[];
    try {
      scripts = [...readScripts(await vscode.workspace.fs.readFile(file)).keys()];
    } catch (error) {
      this.server.output.error(error as Error);
      void vscode.window.showErrorMessage(vscode.l10n.t('{0} is not a package that PGDT can read.', file.fsPath));
      return;
    }

    const script = await vscode.window.showQuickPick(scripts, { title: vscode.l10n.t('The scripts of {0}', vscode.workspace.asRelativePath(file)) });
    if (script !== undefined) {
      const document = await vscode.workspace.openTextDocument(file.with({ scheme: packageFileScheme, path: `/${script}`, query: file.toString() }));
      await vscode.window.showTextDocument(await vscode.languages.setTextDocumentLanguage(document, languageId));
    }
  }

  private async checkInstallation(): Promise<void> {
    let version: string;
    try {
      version = (await promisify(execFile)('dotnet', ['--version'])).stdout.trim();
    } catch (error) {
      this.server.output.error(error as Error);
      const get = vscode.l10n.t('Get the .NET SDK');
      if (await vscode.window.showErrorMessage(vscode.l10n.t('There is no .NET SDK. PGDT needs it to read and build projects. After you install it, restart VS Code.'), get) === get) {
        await vscode.env.openExternal(vscode.Uri.parse('https://dotnet.microsoft.com/download'));
      }

      return;
    }

    void vscode.window.showInformationMessage(vscode.l10n.t('The .NET SDK {0} is installed. PGDT needs version {1} or a later one.', version, '11'));
  }

  private async goToDefinition(place: Place): Promise<void> {
    const location = place !== undefined && 'type' in place && place.type === 'element' ? place.element.location : undefined;
    if (location !== undefined) {
      const { start, end } = location.range;
      await vscode.window.showTextDocument(vscode.Uri.parse(location.uri), { selection: new vscode.Range(start.line, start.character, end.line, end.character) });
    }
  }

  private async copyScript(place: Place): Promise<void> {
    if (place !== undefined && 'type' in place && place.type === 'element') {
      const script = await this.server.script(place.project.toString(), place.element.id);
      if (script !== undefined) {
        await vscode.env.clipboard.writeText(script);
      }
    }
  }

  private async revealFile(place: Place): Promise<void> {
    if (place !== undefined && 'type' in place && (place.type === 'element' || place.type === 'project')) {
      const uri = place.type === 'project' ? place.project : place.element.location && vscode.Uri.parse(place.element.location.uri);
      await vscode.commands.executeCommand('revealInExplorer', uri);
    }
  }

  /** The project that a command is about: the one of the node, of the open file, the only one, or the one that the user picks. */
  private async projectOf(place: Place): Promise<vscode.Uri | undefined> {
    const projects = [...this.documents.projects.values()];
    const known = place instanceof vscode.Uri ? this.documents.projectOf(place)
      : place === undefined ? this.documents.projectOf(vscode.window.activeTextEditor?.document.uri)
      : 'isFolder' in place ? this.documents.projectOf(vscode.Uri.joinPath(place.uri, '_'))
      : 'project' in place ? place.project : undefined;
    return known ?? (projects.length <= 1 ? projects[0] : (await vscode.window.showQuickPick(projects.map(uri => ({ label: vscode.workspace.asRelativePath(uri), uri })), { title: vscode.l10n.t('Which project?') }))?.uri);
  }
}

const exists = (uri: vscode.Uri) => vscode.workspace.fs.stat(uri).then(() => true, () => false);
