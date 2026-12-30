import { setFailed, setOutput } from '@actions/core';
import { build } from '../../integrations/shared/build.ts';
import { publish, report, script } from '../../integrations/shared/deploy.ts';
import { Problem } from '../../integrations/shared/host.ts';
import { flag } from '../../integrations/shared/inputs.ts';
import { findOrInstall } from '../../integrations/shared/tool.ts';
import package_ from '../package.json' with { type: 'json' };
import { comment } from './comment.ts';
import { github } from './host.ts';

const { version } = package_;
const actions = {
  build: () => build(github, version),
  publish: () => publish(github, version),
  report: () => report(github, version, flag(github, 'comment') ? comment : undefined),
  script: () => script(github, version),
  'setup-pgdt': async () => setOutput('path', await findOrInstall(github, version, true)),
};

/** Runs an action: the folder of each action calls this with its name. */
export async function run(name: keyof typeof actions): Promise<void> {
  try {
    await actions[name]();
  } catch (error) {
    setFailed(error instanceof Problem ? github.text(error.key, error.values) : (error as Error).message);
  }
}
