import { type ChildProcess, spawn } from 'node:child_process';
import { chmodSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { delimiter, join, resolve } from 'node:path';
import { onTestFinished } from 'vitest';
import { parse } from 'yaml';

/** One job of a workflow, with a runner that does what the one of GitHub does. */
export class Job {
  readonly folder = mkdtempSync(join(tmpdir(), 'pgdt action é '));
  readonly environment: Record<string, string> = {};
  readonly #tools = join(this.folder, 'tools');

  constructor() {
    onTestFinished(() => rmSync(this.folder, { recursive: true, force: true }));
    for (const name of ['tools', 'temp', 'cache']) {
      mkdirSync(join(this.folder, name));
    }
  }

  /** Puts a program in the path. It is a script for Node, which writes in calls.json how it was called. */
  program(name: string, script: string): this {
    const file = join(this.#tools, name);
    writeFileSync(file, `#!${process.execPath}
const fs = require('node:fs');
const args = process.argv.slice(2);
const option = name => args[args.indexOf(name) + 1];
fs.appendFileSync(${JSON.stringify(join(this.folder, 'calls.json'))}, JSON.stringify({ name: ${JSON.stringify(name)}, args, env: process.env }) + '\\n');
${script}
`);
    chmodSync(file, 0o755);
    return this;
  }

  get calls(): { name: string; args: string[]; env: Record<string, string> }[] {
    return this.read('calls.json').split('\n').filter(line => line !== '').map(line => JSON.parse(line));
  }

  read(path: string): string {
    try {
      return readFileSync(join(this.folder, path), 'utf8');
    } catch {
      return '';
    }
  }

  async run(action: string, inputs: Record<string, string> = {}): Promise<{ code: number; log: string; outputs: Record<string, string>; summary: string }> {
    const definition = parse(readFileSync(`${action}/action.yml`, 'utf8')) as { inputs: Record<string, { default?: string }>; runs: { main: string } };
    for (const name of Object.keys(inputs)) {
      if (!(name in definition.inputs)) {
        throw new Error(`action.yml has no input ${name}`);
      }
    }

    // There is no service for artifacts here.
    const values = { ...Object.fromEntries(Object.entries(definition.inputs).map(([name, input]) => [name, input.default ?? ''])), artifact: '', ...inputs };
    for (const file of ['output', 'summary', 'path', 'env']) {
      writeFileSync(join(this.folder, file), '');
    }

    const child: ChildProcess = spawn(process.execPath, [resolve(action, definition.runs.main)], {
      cwd: this.folder,
      env: {
        ...this.environment,
        ...Object.fromEntries(Object.entries(values).map(([name, value]) => [`INPUT_${name.toUpperCase()}`, value])),
        PATH: [this.#tools, '/usr/bin', '/bin'].join(delimiter),
        HOME: this.folder,
        RUNNER_TEMP: join(this.folder, 'temp'),
        RUNNER_TOOL_CACHE: join(this.folder, 'cache'),
        GITHUB_OUTPUT: join(this.folder, 'output'),
        GITHUB_STEP_SUMMARY: join(this.folder, 'summary'),
        GITHUB_PATH: join(this.folder, 'path'),
        GITHUB_ENV: join(this.folder, 'env'),
        ACTIONS_RUNTIME_TOKEN: 'runtime-token',
      },
    });
    let log = '';
    child.stdout!.on('data', data => log += data);
    child.stderr!.on('data', data => log += data);
    const code = await new Promise<number>(done => child.on('close', done));
    const outputs = Object.fromEntries([...this.read('output').matchAll(/^(.+?)<<(ghadelimiter_\S+)\n([\s\S]*?)\n\2$/gm)].map(match => [match[1]!, match[3]!]));
    return { code, log, outputs, summary: this.read('summary') };
  }
}

/** What GitHub would show: without the lines that say what to hide, and without what they hide. */
export function shown(log: string): string {
  const hidden = [...log.matchAll(/^::add-mask::(.*)$/gm)].map(match => match[1]!.replaceAll('%25', '%'));
  return hidden.reduce((all, value) => all.replaceAll(value, '***'), log.replaceAll(/^::add-mask::.*\n/gm, ''));
}
