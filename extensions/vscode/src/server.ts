import { existsSync } from 'node:fs';
import * as vscode from 'vscode';
import { LanguageClient, type LanguageClientOptions, RequestType, State } from 'vscode-languageclient/node';
import { keyOf } from './projects.ts';
import { type BuildStatus, type ProjectInfo, type ProjectModel, protocolVersion } from './protocol.ts';

export const languageId = 'pgdt-sql';
export const packageScheme = 'pgdt-package';

/** The language server and what it says of the projects. */
export class Server implements vscode.Disposable {
  readonly output = vscode.window.createOutputChannel('PGDT', { log: true });
  private readonly projects = new Map<string, ProjectInfo>();
  private readonly changed = new vscode.EventEmitter<void>();
  private client: LanguageClient | undefined;
  private starting: Promise<void> | undefined;
  private restarting = Promise.resolve();

  /** A project, its state or its content changed. */
  readonly onDidChange = this.changed.event;

  constructor(private readonly context: vscode.ExtensionContext) {}

  project = (uri: vscode.Uri) => this.projects.get(keyOf(uri));

  get isRunning(): boolean {
    return this.client?.state === State.Running;
  }

  /** Starts it once. Someone who waits for it gets nothing when it cannot start: a message said why. */
  start(): Promise<void> {
    return this.starting ??= this.startNew().catch(error => {
      this.output.error(error);
      const show = vscode.l10n.t('Show the Output');
      void vscode.window.showErrorMessage(vscode.l10n.t('The language server of PGDT cannot start.'), show).then(choice => choice === show && this.output.show());
    });
  }

  /** One at a time: two in a row would leave two servers. */
  restart(): Promise<void> {
    return this.restarting = this.restarting.then(async () => {
      await this.stop();
      await this.start();
    });
  }

  async stop(): Promise<void> {
    // A client that starts cannot stop.
    await this.starting;
    const client = this.client;
    this.client = undefined;
    this.starting = undefined;
    this.projects.clear();
    this.changed.fire();
    await client?.dispose().catch(error => this.output.error(error));
  }

  dispose(): void {
    void this.stop();
    this.output.dispose();
  }

  model = (project: string) => this.ask<ProjectModel>('pgdt/projectModel', { project });
  buildStatus = (project: string) => this.ask<BuildStatus>('pgdt/buildStatus', { project });
  script = async (project: string, element: string) => (await this.ask<{ script: string }>('pgdt/elementScript', { project, element }))?.script;

  /** A script of a Package that a project references. */
  async document(uri: vscode.Uri): Promise<string | undefined> {
    await this.start();
    return (await this.ask<{ text: string }>('pgdt/document', { uri: uri.toString() }))?.text;
  }

  private keep(project: ProjectInfo): void {
    this.projects.set(keyOf(vscode.Uri.parse(project.uri)), project);
  }

  private async ask<T>(method: string, parameters: object): Promise<T | undefined> {
    try {
      // The server answers null for nothing.
      return await this.client?.sendRequest(new RequestType<object, T | null, void>(method), parameters) ?? undefined;
    } catch (error) {
      // A project that cannot be read has no model. Its Diagnostics say why.
      this.output.debug(`${method}: ${error}`);
      return undefined;
    }
  }

  private async startNew(): Promise<void> {
    const command = vscode.workspace.getConfiguration('pgdt').get<string>('server.path')
      || vscode.Uri.joinPath(this.context.extensionUri, 'server', process.platform === 'win32' ? 'pgdt-language-server.exe' : 'pgdt-language-server').fsPath;
    if (!existsSync(command)) {
      throw new Error(vscode.l10n.t('There is no program {0}.', command));
    }

    const options: LanguageClientOptions = {
      // The project files and the refactorlogs too: a rename changes them, with the changes that nobody saved.
      documentSelector: [
        { scheme: 'file', language: languageId },
        { scheme: 'file', pattern: '**/*.pgproj' },
        { scheme: 'file', pattern: '**/*.refactorlog.json' },
      ],
      outputChannel: this.output,
    };
    const client = new LanguageClient('pgdt', 'PGDT', { command }, options);
    client.onNotification('pgdt/projectChanged', (project: ProjectInfo) => {
      this.keep(project);
      this.changed.fire();
    });
    client.onNotification('pgdt/projectRemoved', ({ project }: { project: string }) => {
      this.projects.delete(keyOf(vscode.Uri.parse(project)));
      this.changed.fire();
    });
    client.onNotification('pgdt/renamePlaces', ({ places }: { places: { uri: string; range: { start: { line: number; character: number } } }[] }) => {
      const locations = places.map(({ uri, range: { start } }) => new vscode.Location(vscode.Uri.parse(uri), new vscode.Position(start.line, start.character)));
      const editor = vscode.window.activeTextEditor;
      if (editor !== undefined && locations.length > 0) {
        void vscode.commands.executeCommand('editor.action.peekLocations', editor.document.uri, editor.selection.active, locations, 'peek');
      }
    });
    this.client = client;
    await client.start();
    const known = await this.ask<{ protocolVersion: number; projects: ProjectInfo[] }>('pgdt/projects', {});
    if (known !== undefined && known.protocolVersion !== protocolVersion) {
      void vscode.window.showWarningMessage(vscode.l10n.t('The language server and the extension do not have the same version. Update the extension, or empty the setting {0}.', 'pgdt.server.path'));
    }

    known?.projects.forEach(project => this.keep(project));
    this.changed.fire();
  }
}
