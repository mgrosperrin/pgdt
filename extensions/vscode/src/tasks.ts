import * as vscode from 'vscode';
import type { Documents } from './documents.ts';
import type { Server } from './server.ts';

export type Target = 'build' | 'rebuild' | 'clean';

const argumentsOf: Record<Target, string[]> = { build: ['build'], rebuild: ['build', '--no-incremental'], clean: ['clean'] };

/** The builds of each project, with `dotnet`. */
export class Tasks implements vscode.TaskProvider {
  constructor(private readonly server: Server, private readonly documents: Documents) {}

  provideTasks(): vscode.Task[] {
    return [...this.documents.projects.values()].flatMap(project => (['build', 'rebuild', 'clean'] as const).map(target => this.create(project, target)));
  }

  resolveTask(task: vscode.Task): vscode.Task | undefined {
    const { project, target } = task.definition as unknown as { project: string; target: Target };
    const folder = typeof task.scope === 'object' ? task.scope : vscode.workspace.workspaceFolders?.[0];
    return folder === undefined || !(target in argumentsOf) ? undefined : this.create(vscode.Uri.joinPath(folder.uri, project), target, task.definition);
  }

  create(project: vscode.Uri, target: Target, definition?: vscode.TaskDefinition): vscode.Task {
    const path = vscode.workspace.asRelativePath(project, false);
    const labels: Record<Target, string> = {
      build: vscode.l10n.t('Build {0}', path),
      rebuild: vscode.l10n.t('Rebuild {0}', path),
      clean: vscode.l10n.t('Clean {0}', path),
    };
    // PGDT.Sdk and MSBuild write complete paths, whatever the folder of the workspace.
    const execution = new vscode.ProcessExecution('dotnet', [...argumentsOf[target], project.fsPath, '-p:GenerateFullPaths=true', '-consoleLoggerParameters:NoSummary', '-nologo'], {
      cwd: vscode.Uri.joinPath(project, '..').fsPath,
    });
    // The language server already shows the problems of the scripts.
    const matchers = ['$pgdt-project', '$pgdt-project-line', ...(this.server.isRunning ? [] : ['$pgdt'])];
    const task = new vscode.Task(definition ?? { type: 'pgdt', project: path, target }, vscode.workspace.getWorkspaceFolder(project) ?? vscode.TaskScope.Workspace, labels[target], 'pgdt', execution, matchers);
    task.group = target === 'build' ? vscode.TaskGroup.Build : target === 'rebuild' ? vscode.TaskGroup.Rebuild : vscode.TaskGroup.Clean;
    task.presentationOptions = { reveal: vscode.TaskRevealKind.Silent, clear: true };
    return task;
  }
}
