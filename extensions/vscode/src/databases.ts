import { randomUUID } from 'node:crypto';
import * as vscode from 'vscode';
import { parseJsonc, toArguments } from './cli.ts';
import { ComparePanel } from './compare/panel.ts';
import type { SideName } from './compare/protocol.ts';
import { type Connection, type Connections, sslModes } from './connections.ts';
import type { Deployment } from './deployment.ts';
import type { Documents } from './documents.ts';
import type { Node } from './explorer.ts';
import { askPassword, Failure, type Pgdt, type Side, withProgress } from './pgdt.ts';

/** The list of connections, in the bar of PGDT. */
export class ConnectionsView implements vscode.TreeDataProvider<Connection> {
  private readonly changed = new vscode.EventEmitter<void>();
  readonly onDidChangeTreeData = this.changed.event;
  connections!: Connections;

  refresh = () => this.changed.fire();
  getChildren = (connection?: Connection) => connection === undefined ? this.connections.all : [];

  getTreeItem(connection: Connection): vscode.TreeItem {
    const item = new vscode.TreeItem(connection.name);
    item.id = connection.id;
    item.description = `${connection.host}/${connection.database}`;
    item.iconPath = new vscode.ThemeIcon('server');
    item.contextValue = 'connection';
    return item;
  }
}

type Place = Node | Connection | vscode.Uri | undefined;

const isConnection = (place: Place): place is Connection => place !== undefined && 'auth' in place;

/** What the user does with a database: connections, comparisons, deployments and imports. */
export class DatabaseCommands {
  constructor(
    private readonly extension: vscode.Uri,
    private readonly pgdt: Pgdt,
    private readonly deployment: Deployment,
    private readonly connections: Connections,
    private readonly documents: Documents,
    private readonly projectOf: (place: Node | vscode.Uri | undefined) => Promise<vscode.Uri | undefined>,
  ) {}

  register(): vscode.Disposable[] {
    const commands: Record<string, (place?: Place) => Promise<unknown>> = {
      compare: async place => this.showCompare(await this.sidesFrom(place)),
      openCompare: place => this.openCompare(place),
      publish: place => this.publish(place),
      import: place => this.import(place),
      addConnection: () => this.editConnection(),
      editConnection: place => this.editConnection(isConnection(place) ? place : undefined),
      deleteConnection: place => this.deleteConnection(place),
    };
    return Object.entries(commands).map(([name, action]) => vscode.commands.registerCommand(`pgdt.${name}`, (place?: Place) => this.pgdt.report(async () => void await action(place))));
  }

  /** Opens a comparison. The tests drive it as its page does. */
  showCompare = (sides: Partial<Record<SideName, Side>> = {}): ComparePanel => ComparePanel.show({
    extension: this.extension, pgdt: this.pgdt, deployment: this.deployment, connections: this.connections,
    pickSide: title => this.pickSide(title),
    onProjectChanged: () => void this.documents.find(),
  }, sides);

  /** A project or a package is what someone wants, and a database is what changes. */
  private async sidesFrom(place: Place): Promise<Partial<Record<SideName, Side>>> {
    if (isConnection(place)) {
      return { target: { type: 'connection', connection: place } };
    }

    if (place instanceof vscode.Uri && /\.pgpac$/i.test(place.path)) {
      return { source: { type: 'package', uri: place } };
    }

    const project = place === undefined && this.documents.projects.size !== 1 ? undefined : await this.projectOf(place);
    return project === undefined ? {} : { source: { type: 'project', uri: project } };
  }

  private async openCompare(place: Place): Promise<void> {
    const file = place instanceof vscode.Uri ? place : (await vscode.window.showOpenDialog({ filters: { [vscode.l10n.t('Comparisons of PGDT')]: ['json'] } }))?.[0];
    if (file !== undefined && !await this.showCompare().load(file)) {
      throw new Failure(vscode.l10n.t('{0} is not a comparison of PGDT.', file.fsPath));
    }
  }

  private async pickSide(title: string): Promise<Side | undefined> {
    const add = vscode.l10n.t('Add a Connection...');
    const open = vscode.l10n.t('Open a Package...');
    const choice = await vscode.window.showQuickPick<vscode.QuickPickItem & { side?: Side }>([
      ...[...this.documents.projects.values()].map(uri => ({ label: vscode.workspace.asRelativePath(uri), iconPath: new vscode.ThemeIcon('database'), side: { type: 'project', uri } as const })),
      ...this.connections.all.map(connection => ({ label: connection.name, description: `${connection.host}/${connection.database}`, iconPath: new vscode.ThemeIcon('server'), side: { type: 'connection', connection } as const })),
      { label: open, iconPath: new vscode.ThemeIcon('package') },
      { label: add, iconPath: new vscode.ThemeIcon('add') },
    ], { title });
    if (choice === undefined || choice.side !== undefined) {
      return choice?.side;
    }

    if (choice.label === add) {
      const connection = await this.editConnection();
      return connection && { type: 'connection', connection };
    }

    const uri = (await vscode.window.showOpenDialog({ filters: { [vscode.l10n.t('Packages of PGDT')]: ['pgpac'] } }))?.[0];
    return uri && { type: 'package', uri };
  }

  private async pickConnection(title: string): Promise<Connection | undefined> {
    const add = vscode.l10n.t('Add a Connection...');
    const choice = this.connections.all.length === 0 ? { label: add } : await vscode.window.showQuickPick<vscode.QuickPickItem & { connection?: Connection }>([
      ...this.connections.all.map(connection => ({ label: connection.name, description: `${connection.host}/${connection.database}`, connection })),
      { label: add },
    ], { title });
    return choice?.label === add && !('connection' in choice && choice.connection) ? await this.editConnection() : (choice as { connection?: Connection } | undefined)?.connection;
  }

  /** Publishes a package or a project, maybe with a profile of the workspace. */
  private async publish(place: Place): Promise<void> {
    const source: Side | undefined = place instanceof vscode.Uri && /\.pgpac$/i.test(place.path) ? { type: 'package', uri: place }
      : await this.projectOf(isConnection(place) ? undefined : place).then(uri => uri && { type: 'project', uri });
    if (source === undefined) {
      return;
    }

    const profiles = await vscode.workspace.findFiles('**/*.publish.json', '**/{node_modules,bin,obj}/**');
    const without = vscode.l10n.t('Without a Profile');
    const profile = profiles.length === 0 ? { label: without, uri: undefined } : await vscode.window.showQuickPick(
      [...profiles.map(uri => ({ label: vscode.workspace.asRelativePath(uri), uri })), { label: without, uri: undefined }],
      { title: vscode.l10n.t('Which publish profile?') },
    );
    if (profile === undefined) {
      return;
    }

    // A profile names its connection: it never has one.
    const name = profile.uri && await readConnectionName(profile.uri);
    const connection = (isConnection(place) ? place : undefined) ?? (name === undefined ? undefined : this.connections.named(name)) ?? await this.pickConnection(name === undefined ? vscode.l10n.t('Publish to which database?') : vscode.l10n.t('No connection has the name {0} of the profile. Publish to which database?', name));
    if (connection !== undefined) {
      await this.deployment.publish({
        source, target: { type: 'connection', connection }, args: toArguments({ profile: profile.uri?.fsPath }),
        warning: name !== undefined && name !== connection.name ? vscode.l10n.t('The profile is for {0}.', name) : undefined,
      });
    }
  }

  private async import(place: Place): Promise<void> {
    const connection = isConnection(place) ? place : await this.pickConnection(vscode.l10n.t('Import which database?'));
    if (connection === undefined) {
      return;
    }

    const name = await vscode.window.showInputBox({
      title: vscode.l10n.t('Import {0}', connection.name), prompt: vscode.l10n.t('The name of the project'), value: connection.database, ignoreFocusOut: true,
      validateInput: text => /^[^\\/:*?"<>|]*[^\\/:*?"<>|. ]$/.test(text) ? undefined : vscode.l10n.t('A folder cannot have this name.'),
    });
    const layout = name && await vscode.window.showQuickPick([
      { id: 'by-schema-kind', label: vscode.l10n.t('A folder for each schema, then for each kind'), description: 'app/Tables/orders.sql' },
      { id: 'by-kind', label: vscode.l10n.t('A folder for each kind'), description: 'Tables/app.orders.sql' },
      { id: 'by-schema', label: vscode.l10n.t('A folder for each schema'), description: 'app/orders.sql' },
    ], { title: vscode.l10n.t('Where do the scripts go?'), ignoreFocusOut: true });
    const parent = layout && (await vscode.window.showOpenDialog({
      canSelectFiles: false, canSelectFolders: true, defaultUri: vscode.workspace.workspaceFolders?.[0]?.uri, openLabel: vscode.l10n.t('Create Here'), title: vscode.l10n.t('The folder that will have the project {0}', name),
    }))?.[0];
    if (!parent || !layout) {
      return;
    }

    const folder = vscode.Uri.joinPath(parent, name);
    const { args, passwords } = await this.pgdt.sides({ connection: { type: 'connection', connection } });
    const { files, unsupported } = await withProgress(vscode.l10n.t('Import {0}', connection.name), async (signal, say) =>
      this.pgdt.check(await this.pgdt.run<{ files: unknown[]; unsupported: unknown[] }>(['import', '--output-directory', folder.fsPath, '--name', name, '--layout', layout.id, ...args], passwords, signal, say)));
    await this.documents.find();
    const text = vscode.l10n.t('The project {0} has {1} files. What it could not take: {2}.', name, files.length, unsupported.length);
    const open = vscode.l10n.t('Open the Folder');
    const isHere = vscode.workspace.getWorkspaceFolder(folder) !== undefined;
    if (await vscode.window.showInformationMessage(text, ...(isHere ? [] : [open])) === open) {
      await vscode.commands.executeCommand('vscode.openFolder', folder);
    }
  }

  /** Asks each part of a connection, with those of the old one. */
  private async editConnection(old?: Connection): Promise<Connection | undefined> {
    const title = old?.name ?? vscode.l10n.t('A new connection');
    const ask = (prompt: string, value: string, validateInput: (text: string) => string | undefined = text => text.trim() === '' ? vscode.l10n.t('Write something.') : undefined) =>
      vscode.window.showInputBox({ title, prompt, value, validateInput, ignoreFocusOut: true });
    const host = await ask(vscode.l10n.t('The server'), old?.host ?? 'localhost');
    const port = host && await ask(vscode.l10n.t('The port'), String(old?.port ?? 5432), text => /^\d{1,5}$/.test(text) && Number(text) > 0 && Number(text) < 65536 ? undefined : vscode.l10n.t('This is not a port.'));
    const database = port && await ask(vscode.l10n.t('The database'), old?.database ?? 'postgres');
    const user = database && await ask(vscode.l10n.t('The user'), old?.user ?? 'postgres');
    const sslMode = user && await vscode.window.showQuickPick([...new Set([old?.sslMode ?? sslModes[0]!, ...sslModes])], { title, placeHolder: vscode.l10n.t('The SSL mode. VerifyFull is the safest'), ignoreFocusOut: true });
    const auth = sslMode && await vscode.window.showQuickPick([{ label: vscode.l10n.t('A password'), id: 'password' as const }, { label: 'Microsoft Entra ID', id: 'entra' as const }], { title, placeHolder: vscode.l10n.t('How to connect'), ignoreFocusOut: true });
    const name = auth && await ask(vscode.l10n.t('A name for this connection'), old?.name ?? `${host}/${database}`, text => text.trim() === '' ? vscode.l10n.t('Write something.')
      : this.connections.all.some(other => other.name === text.trim() && other.id !== old?.id) ? vscode.l10n.t('Another connection has this name.') : undefined);
    if (!host || !port || !database || !user || !sslMode || !auth || !name) {
      return undefined;
    }

    const connection: Connection = { id: old?.id ?? randomUUID(), name: name.trim(), host: host.trim(), port: Number(port), database, user, sslMode, auth: auth.id };
    await this.connections.save(connection);
    if (auth.id === 'password') {
      const password = await askPassword(connection.name);
      if (password !== undefined) {
        const save = vscode.l10n.t('Keep it in the safe of this computer');
        const choice = await vscode.window.showQuickPick([save, vscode.l10n.t('Ask again in the next window')], { title, ignoreFocusOut: true });
        await this.connections.setPassword(connection.id, password, choice === save);
      }
    }

    return connection;
  }

  private async deleteConnection(place: Place): Promise<void> {
    if (isConnection(place)) {
      const remove = vscode.l10n.t('Delete');
      if (await vscode.window.showWarningMessage(vscode.l10n.t('Delete the connection {0}? The database does not change.', place.name), { modal: true }, remove) === remove) {
        await this.connections.delete(place.id);
      }
    }
  }
}

async function readConnectionName(profile: vscode.Uri): Promise<string | undefined> {
  try {
    const { connection } = parseJsonc(new TextDecoder().decode(await vscode.workspace.fs.readFile(profile))) as { connection?: unknown };
    return typeof connection === 'string' ? connection : undefined;
  } catch {
    // pgdt says what is wrong with it.
    return undefined;
  }
}
