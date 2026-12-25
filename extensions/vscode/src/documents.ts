import * as vscode from 'vscode';
import { isSkipped, keyOf, ownerOf } from './projects.ts';
import { languageId } from './server.ts';

/**
 * The project files of the workspace, and the scripts next to them. Only these scripts get the language of PGDT: another
 * extension keeps the other SQL files.
 */
export class Documents implements vscode.Disposable {
  readonly projects = new Map<string, vscode.Uri>();
  private readonly changed = new vscode.EventEmitter<void>();
  private readonly watcher = vscode.workspace.createFileSystemWatcher('**/*.pgproj', false, true, false);
  private readonly disposables: vscode.Disposable[];
  /** Those that already had their language: when the user chooses another one, it stays. */
  private readonly seen = new WeakSet<vscode.TextDocument>();

  readonly onDidChange = this.changed.event;

  constructor() {
    this.disposables = [
      this.watcher,
      this.changed,
      this.watcher.onDidCreate(uri => this.add(uri)),
      this.watcher.onDidDelete(uri => {
        if (this.projects.delete(keyOf(uri))) {
          this.update();
        }
      }),
      vscode.workspace.onDidOpenTextDocument(document => this.adopt(document)),
      vscode.workspace.onDidChangeWorkspaceFolders(() => this.find()),
      // The watcher says nothing of the files of a folder that moves.
      vscode.workspace.onDidRenameFiles(() => this.find()),
      vscode.workspace.onDidDeleteFiles(() => this.find()),
    ];
  }

  async find(): Promise<void> {
    const found = await vscode.workspace.findFiles('**/*.pgproj', '**/{node_modules,bin,obj}/**');
    this.projects.clear();
    found.filter(uri => !isIgnored(uri)).sort((a, b) => a.path < b.path ? -1 : 1).forEach(uri => this.projects.set(keyOf(uri), uri));
    this.update();
  }

  /** The project of a file, or none. */
  projectOf(uri: vscode.Uri | undefined): vscode.Uri | undefined {
    return uri?.scheme === 'file' ? this.projects.get(ownerOf(keyOf(uri), this.projects.keys()) ?? '') : undefined;
  }

  add(uri: vscode.Uri): void {
    if (!isIgnored(uri) && !this.projects.has(keyOf(uri))) {
      this.projects.set(keyOf(uri), uri);
      this.update();
    }
  }

  dispose(): void {
    this.disposables.forEach(disposable => disposable.dispose());
  }

  private update(): void {
    void vscode.commands.executeCommand('setContext', 'pgdt.hasProjects', this.projects.size > 0);
    vscode.workspace.textDocuments.forEach(document => this.adopt(document));
    this.changed.fire();
  }

  private adopt(document: vscode.TextDocument): void {
    if (document.languageId !== languageId && !this.seen.has(document) && /\.sql$/i.test(document.uri.path) && this.projectOf(document.uri) !== undefined) {
      this.seen.add(document);
      void vscode.languages.setTextDocumentLanguage(document, languageId);
    }
  }
}

const isIgnored = (uri: vscode.Uri) => isSkipped(vscode.workspace.asRelativePath(uri, false));
