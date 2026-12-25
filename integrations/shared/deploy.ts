import { existsSync, mkdirSync, mkdtempSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import type { Connection } from './connection.ts';
import { type Host, type MessageKey, Problem } from './host.ts';
import { flag, planArguments } from './inputs.ts';
import { check, databaseEnvironment, run } from './program.ts';
import { findOrInstall } from './tool.ts';

/** Runs a command of pgdt about a database, once or more. */
async function withDatabase(host: Host, version: string, args: string[], action: (call: (...more: string[]) => Promise<{ code: number; output: string }>, connection: Connection) => Promise<void>): Promise<void> {
  const program = await findOrInstall(host, version);
  const connection = await host.connect();
  try {
    const env = databaseEnvironment(host, connection);
    const target = [...(connection.target === '' ? [] : ['--target', connection.target]), ...(connection.isEntra ? ['--auth', 'entra'] : [])];
    await action(async (...more) => {
      await connection.renew();
      return await run(host, program, [...args, ...target, ...more], env);
    }, connection);
  } finally {
    connection.close();
  }
}

/** @param comment Writes the report where people discuss the change. */
export async function report(host: Host, version: string, comment: (markdown: string) => Promise<void> = async () => {}): Promise<void> {
  const failOnChanges = flag(host, 'fail-on-changes');
  await withDatabase(host, version, ['report', ...planArguments(host)], async (call, connection) => {
    const file = join(mkdtempSync(join(host.temporary, 'pgdt-report-')), 'report.md');
    const { code } = await call('--output', 'markdown', '--output-file', file);
    if (existsSync(file)) {
      // A deployment that cannot run has a report too, which says why.
      // A log hides the secrets of the job. A summary, a comment and an artifact are files: nobody hides anything there.
      const markdown = connection.secrets.reduce((all, value) => all.replaceAll(value, '***'), readFileSync(file, 'utf8'));
      writeFileSync(file, markdown);
      host.output('report', file);
      await host.summary(markdown);
      if (host.input('artifact') !== '') {
        await host.upload(host.input('artifact'), file);
      }

      await comment(markdown);
    }

    check(host, code);
    const { code: second, output } = await call('--output', 'json');
    check(host, second);
    // The steps are not all changes: the scripts of the project always run.
    const { create, alter, replace, rename, drop } = (JSON.parse(output) as { summary: Record<'create' | 'alter' | 'replace' | 'rename' | 'drop', number> }).summary;
    const count = create + alter + replace + rename + drop;
    host.output('has-changes', String(count > 0));
    host.info(count > 0 ? host.text('report.changes', { count }) : host.text('report.none'));
    if (failOnChanges && count > 0) {
      throw new Problem('report.failOnChanges');
    }
  });
}

export async function script(host: Host, version: string): Promise<void> {
  await withDatabase(host, version, ['script', ...planArguments(host)], async call => {
    const asked = host.input('output-file');
    const file = asked === '' ? join(mkdtempSync(join(host.temporary, 'pgdt-script-')), 'deploy.sql') : resolve(asked);
    const { code, output } = await call('--output', 'json');
    check(host, code);
    mkdirSync(dirname(file), { recursive: true });
    writeFileSync(file, (JSON.parse(output) as { script: string }).script);
    host.info(host.text('script.written', { path: file }));
    host.output('script', file);
    if (host.input('artifact') !== '') {
      await host.upload(host.input('artifact'), file);
    }
  });
}

const outcomes: Record<string, MessageKey> = {
  published: 'publish.published',
  tried: 'publish.tried',
  nothingToDo: 'publish.nothingToDo',
  blocked: 'publish.blocked',
  failed: 'publish.failed',
};

export async function publish(host: Host, version: string): Promise<void> {
  const args = ['publish', ...planArguments(host), ...(flag(host, 'dry-run') ? ['--dry-run'] : [])];
  for (const name of ['lock-timeout', 'statement-timeout', 'command-timeout'].filter(name => host.input(name) !== '')) {
    args.push(`--${name}`, host.input(name));
  }

  await withDatabase(host, version, args, async call => {
    const { code, output } = await call('--output', 'json');
    const { outcome, steps } = (output === '' ? {} : JSON.parse(output)) as { outcome?: string; steps?: number };
    const key = outcomes[outcome ?? ''];
    if (key !== undefined) {
      host.output('outcome', outcome!);
      const result = host.text(key, { count: steps ?? 0 });
      host.info(result);
      await host.summary(`### ${host.text('publish.title')}\n\n${result}\n`);
    }

    check(host, code);
  });
}
