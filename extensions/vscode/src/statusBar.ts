import * as vscode from 'vscode';
import type { Documents } from './documents.ts';
import type { Server } from './server.ts';

/** The project of the open file: its version of PostgreSQL, and whether it can be built. */
export class StatusBar implements vscode.Disposable {
  private readonly item = vscode.window.createStatusBarItem('pgdt.project', vscode.StatusBarAlignment.Left, 10);
  private readonly disposables: vscode.Disposable[];
  private timer: NodeJS.Timeout | undefined;
  private version = 0;

  constructor(private readonly server: Server, private readonly documents: Documents) {
    this.item.name = 'PGDT';
    this.item.command = 'pgdt.projects.focus';
    const soon = () => {
      clearTimeout(this.timer);
      this.timer = setTimeout(() => void this.update(), 200);
    };
    this.disposables = [
      this.item,
      server.onDidChange(soon),
      documents.onDidChange(soon),
      vscode.window.onDidChangeActiveTextEditor(soon),
      vscode.languages.onDidChangeDiagnostics(soon),
      vscode.tasks.onDidEndTask(soon),
    ];
  }

  dispose(): void {
    clearTimeout(this.timer);
    this.disposables.forEach(disposable => disposable.dispose());
  }

  private async update(): Promise<void> {
    const project = this.documents.projectOf(vscode.window.activeTextEditor?.document.uri) ?? (this.documents.projects.size === 1 ? [...this.documents.projects.values()][0] : undefined);
    if (project === undefined) {
      this.item.hide();
      return;
    }

    const version = ++this.version;
    const known = this.server.project(project);
    const status = known?.state.id === 'ready' ? await this.server.buildStatus(project.toString()) : undefined;
    if (version !== this.version) {
      return;
    }

    const name = known?.name ?? project.path.split('/').at(-1)!;
    const icon = status === undefined ? (known?.state.id === 'failed' ? 'error' : 'loading~spin') : status.errors > 0 ? 'error' : status.isOutputCurrent ? 'check' : 'database';
    const state = status === undefined ? known?.state.label ?? ''
      : status.errors > 0 ? vscode.l10n.t('Errors: {0}', status.errors)
      : status.isOutputCurrent ? vscode.l10n.t('The package is up to date.')
      : vscode.l10n.t('The scripts changed since the last build.');
    this.item.text = `$(${icon}) ${name}${status === undefined ? '' : ` · PostgreSQL ${status.postgresVersion}`}`;
    this.item.tooltip = state;
    this.item.accessibilityInformation = { label: `${name}, ${state}` };
    this.item.show();
  }
}
