import { spawn } from 'node:child_process';
import { StringDecoder } from 'node:string_decoder';

// Runs pgdt. Nothing here uses VS Code.

/** A message of a result. The text is in the language that --locale asked for. */
export interface Message {
  messageId: string;
  message: string;
}

export interface Diagnostic extends Message {
  code: string;
  severity: 'error' | 'warning' | 'info';
}

/** What every command writes. */
export interface Result {
  diagnostics: Diagnostic[];
}

export interface Run<T> {
  code: number;
  /** Nothing when pgdt could not even write its result. */
  result: (T & Result) | undefined;
}

export interface RunOptions {
  cwd: string;
  /** One for each database, the source first: they go to the standard input, and never to an argument. */
  passwords?: string[];
  /** What pgdt says while it works. */
  onLine?(line: string): void;
  signal?: AbortSignal;
  format?: 'json' | 'markdown';
}

/** pgdt cannot start. */
export class NoProgram extends Error {}

export async function runPgdt<T>(program: string, args: string[], { cwd, passwords = [], onLine, signal, format = 'json' }: RunOptions): Promise<Run<T>> {
  const child = spawn(program, [...args, '--output', format, ...(passwords.length > 0 ? ['--password-stdin'] : [])], { cwd, windowsHide: true, env: { ...process.env, PGDT_CANCEL_WITH_INPUT: '1' } });
  // Windows has no signal for this, and a program that ends at once leaves PostgreSQL at work.
  let end: NodeJS.Timeout | undefined;
  const cancel = () => {
    child.stdin.end();
    end = setTimeout(() => child.kill('SIGKILL'), 20_000);
  };
  signal?.addEventListener('abort', cancel, { once: true });
  try {
    const exit = new Promise<number>((done, fail) => {
      child.on('error', error => fail(new NoProgram(error.message)));
      child.on('close', code => done(code ?? 4));
    });
    // A program that stops early closes its input.
    child.stdin.on('error', () => {});
    // It stays open: its end stops the command.
    child.stdin.write(passwords.map(password => `${password}\n`).join(''));
    let output = '';
    const decoder = new StringDecoder('utf8');
    child.stdout.on('data', (data: Buffer) => output += decoder.write(data));
    let rest = '';
    const errors = new StringDecoder('utf8');
    child.stderr.on('data', (data: Buffer) => {
      const lines = (rest + errors.write(data)).split(/\r?\n/);
      rest = lines.pop()!;
      lines.forEach(line => onLine?.(line));
    });
    const code = await exit;
    if (rest !== '') {
      onLine?.(rest);
    }

    return { code, result: parse(output + decoder.end()) };
  } finally {
    clearTimeout(end);
    child.stdin.destroy();
    signal?.removeEventListener('abort', cancel);
  }
}

function parse<T>(text: string): T | undefined {
  try {
    return JSON.parse(text) as T;
  } catch {
    return undefined;
  }
}

/** The options of a command as arguments: a list has commas, and what is empty is not there. */
export const toArguments = (options: Record<string, unknown>): string[] => Object.entries(options)
  .filter(([, value]) => value !== undefined && value !== '')
  .map(([name, value]) => `--${name.replaceAll(/[A-Z]/g, letter => `-${letter.toLowerCase()}`)}=${value}`);

/** Reads a JSON file as pgdt does, with comments and commas at the end. */
export function parseJsonc(text: string): unknown {
  const without = (from: string, what: RegExp) => from.replaceAll(new RegExp(`("(?:\\\\.|[^"\\\\])*")|${what.source}`, 'g'), (_, string?: string) => string ?? '');
  return JSON.parse(without(without(text, /\/\/.*|\/\*[\s\S]*?\*\//), /,(?=\s*[}\]])/));
}
