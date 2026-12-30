import { spawn } from 'node:child_process';
import { readFileSync } from 'node:fs';
import type { Connection } from './connection.ts';
import { type Host, Problem } from './host.ts';

type Environment = Record<string, string>;

/** What a program needs to run, and no secret of the job: the inputs are variables too. */
const kept = /^(path|pathext|home|userprofile|appdata|localappdata|programdata|programfiles.*|system(root|drive)|windir|comspec|te?mp|tmpdir|lang|lc_.*|tz|no_color|pgdt_.*|pg[a-z]+|dotnet_.*|ssl_cert_(file|dir)|(https?|no|all)_proxy)$/i;
const keptForAzure = /^(azure_.*|identity_.*|msi_.*|imds_.*)$/i;

/** The inputs, and the tokens that the agent has for itself. */
const neverGiven = /^(input_.*|actions_.*|endpoint_(auth|data|url)_.*|secret_.*|securefile_.*|system_accesstoken)$/i;

function select(isKept: (name: string) => boolean): Environment {
  return Object.fromEntries(Object.entries(process.env).filter(([name, value]) => value !== undefined && isKept(name))) as Environment;
}

/** For a build: a private feed can need any variable of the job. */
export const buildEnvironment = (): Environment => select(name => !neverGiven.test(name));

/** For pgdt with a database. */
export function databaseEnvironment(host: Host, connection: Connection): Environment {
  // A project is built before it is deployed.
  const all = /\.pgproj$/i.test(host.input('package')) ? buildEnvironment() : select(name => kept.test(name) || (connection.isEntra && keptForAzure.test(name)));
  const variable = connection.target === '' ? findProfileConnection(host.input('profile')) : undefined;
  const target = variable === undefined ? undefined : process.env[variable];
  if (target) {
    host.secret(target);
    all[variable!] = target;
  }

  return { ...all, ...connection.environment };
}

/** The variable that a publish profile names for its connection string. */
function findProfileConnection(profile: string): string | undefined {
  try {
    return /"connection"\s*:\s*"([^"\\]+)"/.exec(readFileSync(profile, 'utf8'))?.[1];
  } catch {
    // Without a profile, or with one that pgdt explains better.
    return undefined;
  }
}

/** Runs a program. Its messages go to the log. Its result does too, except the lines that isShown refuses; without isShown, none does. */
export async function run(host: Host, program: string, args: string[], env: Environment, isShown?: (line: string) => boolean): Promise<{ code: number; output: string }> {
  const log = host.open();
  try {
    return await new Promise((done, fail) => {
      const parts: Buffer[] = [];
      const child = spawn(program, args, { env, stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true });
      const lines = [child.stderr, ...(isShown ? [child.stdout] : [])].map(stream => {
        const show = (line: string) => stream === child.stdout && !isShown!(line) || log.line(line);
        let rest = '';
        stream.setEncoding('utf8').on('data', (data: string) => {
          const all = (rest + data).split(/\r?\n/);
          rest = all.pop()!;
          all.forEach(show);
        });
        return () => rest === '' || show(rest);
      });
      if (!isShown) {
        child.stdout.on('data', (data: Buffer) => parts.push(data));
      }

      child.on('error', fail);
      child.on('close', code => {
        lines.forEach(end => end());
        done({ code: code ?? -1, output: Buffer.concat(parts).toString('utf8') });
      });
    });
  } finally {
    log.close();
  }
}

/** Stops when pgdt did not do its work. */
export function check(host: Host, code: number): void {
  if (code !== 0) {
    throw code === 1 ? new Problem('exit.project')
      : code === 3 ? new Problem('exit.dataLoss', { input: host.nameOf('allow-data-loss') })
        : code === 4 ? new Problem('exit.failed')
          : new Problem('exit.unknown', { code });
  }
}
