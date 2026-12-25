import * as tl from 'azure-pipelines-task-lib/task.js';
import { build } from '../../shared/build.ts';
import { publish, report, script } from '../../shared/deploy.ts';
import { Problem } from '../../shared/host.ts';
import { findOrInstall } from '../../shared/tool.ts';
import package_ from '../package.json' with { type: 'json' };
import { azure } from './host.ts';

const { version } = package_;
const tasks = {
  PgdtBuild: () => build(azure, version),
  PgdtInstall: async () => azure.output('path', await findOrInstall(azure, version, true)),
  PgdtPublish: () => publish(azure, version),
  PgdtReport: () => report(azure, version),
  PgdtScript: () => script(azure, version),
};

/** Runs a task. Each one has its copy of this program, because the agent downloads them apart. */
export async function run(name: keyof typeof tasks, folder: string): Promise<void> {
  try {
    tl.setResourcePath(`${folder}/task.json`);
    // People write paths from the folder of the sources.
    process.chdir(tl.getVariable('System.DefaultWorkingDirectory') ?? '.');
    await tasks[name]();
    tl.setResult(tl.TaskResult.Succeeded, '');
  } catch (error) {
    tl.setResult(tl.TaskResult.Failed, error instanceof Problem ? azure.text(error.key, error.values) : (error as Error).message);
  }
}
