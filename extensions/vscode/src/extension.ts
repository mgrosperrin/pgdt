import * as vscode from 'vscode';
import type { Catalog } from './catalog.ts';
import { Commands, packageFileScheme } from './commands.ts';
import { Documents } from './documents.ts';
import { Explorer, Files } from './explorer.ts';
import { readScripts } from './package.ts';
import { isSkipped } from './projects.ts';
import { packageScheme, Server } from './server.ts';
import { StatusBar } from './statusBar.ts';
import { Tasks } from './tasks.ts';

export async function activate(context: vscode.ExtensionContext): Promise<{ server: Server; documents: Documents; explorer: Explorer }> {
  const catalog = JSON.parse(new TextDecoder().decode(await vscode.workspace.fs.readFile(vscode.Uri.joinPath(context.extensionUri, 'dist', 'templates.json')))) as Catalog;
  const server = new Server(context);
  const documents = new Documents();
  const explorer = new Explorer(server, documents);
  const files = new Files(documents);
  const tasks = new Tasks(server, documents);
  context.subscriptions.push(
    server,
    documents,
    new StatusBar(server, documents),
    vscode.window.createTreeView('pgdt.projects', { treeDataProvider: explorer, showCollapseAll: true }),
    vscode.window.createTreeView('pgdt.files', { treeDataProvider: files, showCollapseAll: true }),
    vscode.tasks.registerTaskProvider('pgdt', tasks),
    vscode.workspace.registerTextDocumentContentProvider(packageScheme, { provideTextDocumentContent: uri => server.document(uri) }),
    vscode.workspace.registerTextDocumentContentProvider(packageFileScheme, {
      provideTextDocumentContent: async uri => readScripts(await vscode.workspace.fs.readFile(vscode.Uri.parse(uri.query))).get(uri.path.slice(1)),
    }),
    ...new Commands(catalog, server, documents, tasks, explorer, files).register(),
    followDisk(explorer, files),
    // Without a project, there is nothing to start.
    documents.onDidChange(() => documents.projects.size > 0 && void server.start()),
  );
  await documents.find();
  return { server, documents, explorer };
}

/** The trees show the files of the disk, whoever changed them: the user, Git or another program. */
function followDisk(explorer: Explorer, files: Files): vscode.Disposable {
  let timer: NodeJS.Timeout | undefined;
  const watcher = vscode.workspace.createFileSystemWatcher('**/*');
  const refresh = (uri: vscode.Uri, isNew: boolean) => {
    if (!isSkipped(vscode.workspace.asRelativePath(uri, false)) && (isNew || /\.sql$/i.test(uri.path))) {
      clearTimeout(timer);
      timer = setTimeout(() => {
        explorer.refresh();
        files.refresh();
      }, 300);
    }
  };
  return vscode.Disposable.from(
    watcher,
    watcher.onDidCreate(uri => refresh(uri, true)),
    watcher.onDidDelete(uri => refresh(uri, true)),
    watcher.onDidChange(uri => refresh(uri, false)),
    new vscode.Disposable(() => clearTimeout(timer)),
  );
}
