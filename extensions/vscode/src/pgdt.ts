import { existsSync } from 'node:fs';
import * as vscode from 'vscode';
import { type Message, NoProgram, type Result, type Run, runPgdt } from './cli.ts';
import { type Connection, type Connections, toConnectionString } from './connections.ts';

/** A side of a comparison, or the target of a deployment. */
export type Side = { type: 'project' | 'package'; uri: vscode.Uri } | { type: 'connection'; connection: Connection };

export const nameOf = (side: Side): string => side.type === 'connection' ? side.connection.name : vscode.workspace.asRelativePath(side.uri);

/** The user closed a question: there is nothing to say. */
export class Cancelled extends Error {
  /** Whether pgdt had started. */
  constructor(readonly hasStarted = false) {
    super();
  }
}

/** What pgdt or the extension has to say to the user. */
export class Failure extends Error {}

/** Starts pgdt with what it must know: the program, the language, the passwords. */
export class Pgdt {
  constructor(private readonly extension: vscode.Uri, private readonly connections: Connections, private readonly output: vscode.LogOutputChannel) {}

  /** The arguments of the sides, and their passwords in the order that pgdt reads them. */
  async sides(sides: Record<string, Side>): Promise<{ args: string[]; passwords: string[] }> {
    const args: string[] = [];
    const passwords: string[] = [];
    const kinds = new Set(Object.values(sides).flatMap(side => side.type === 'connection' ? [side.connection.auth] : []));
    if (kinds.size > 1) {
      throw new Failure(vscode.l10n.t('One connection uses a password and the other one Microsoft Entra ID. Use the same for both.'));
    }

    for (const [name, side] of Object.entries(sides)) {
      args.push(`--${name}`, side.type === 'connection' ? toConnectionString(side.connection) : side.uri.fsPath);
      if (side.type === 'connection' && side.connection.auth === 'password') {
        passwords.push(await this.passwordOf(side.connection));
      }
    }

    return { args: [...args, ...(kinds.has('entra') ? ['--auth', 'entra'] : [])], passwords };
  }

  /** Runs a command until its end, or until the signal. A project is saved first, because pgdt reads the disk. */
  async run<T>(args: string[], passwords: string[], signal?: AbortSignal, onLine?: (line: string) => void, format?: 'json' | 'markdown'): Promise<Run<T>> {
    await vscode.workspace.saveAll(false);
    const program = this.program;
    if (signal?.aborted) {
      throw new Cancelled();
    }

    this.output.info(`pgdt ${args.join(' ')}`);
    try {
      const run = await runPgdt<T>(program, [...args, '--locale', vscode.env.language], {
        cwd: vscode.workspace.workspaceFolders?.[0]?.uri.fsPath ?? this.extension.fsPath,
        passwords,
        signal,
        format,
        onLine: line => {
          this.output.info(line);
          onLine?.(line);
        },
      });
      if (signal?.aborted) {
        throw new Cancelled(true);
      }

      return run;
    } catch (error) {
      throw error instanceof NoProgram ? new Failure(vscode.l10n.t('There is no program {0}.', program)) : error;
    }
  }

  /** The result of a command that did its work. Otherwise its own errors, and what its exit code means. */
  check<T>({ code, result }: Run<T>, ...accepted: number[]): T & Result {
    if (result !== undefined && (code === 0 || accepted.includes(code))) {
      return result;
    }

    const meanings: Record<number, string> = {
      1: vscode.l10n.t('The project has errors.'),
      3: vscode.l10n.t('This would destroy data. Nothing changed.'),
      4: vscode.l10n.t('pgdt could not do its work.'),
    };
    throw new Failure([meanings[code] ?? vscode.l10n.t('pgdt stopped with the code {0}.', code), ...errorsOf(result)].join('\n'));
  }

  /** Says what went wrong, unless the user stopped it. */
  async report(action: () => Promise<void>): Promise<void> {
    try {
      await action();
    } catch (error) {
      if (!(error instanceof Cancelled)) {
        this.output.error(error as Error);
        const show = vscode.l10n.t('Show the Output');
        void vscode.window.showErrorMessage((error as Error).message, show).then(choice => choice === show && this.output.show());
      }
    }
  }

  private get program(): string {
    const program = vscode.workspace.getConfiguration('pgdt').get<string>('cli.path') || vscode.Uri.joinPath(this.extension, 'server', process.platform === 'win32' ? 'pgdt.exe' : 'pgdt').fsPath;
    if (!existsSync(program)) {
      throw new Failure(vscode.l10n.t('There is no program {0}.', program));
    }

    return program;
  }

  private async passwordOf(connection: Connection): Promise<string> {
    const known = await this.connections.password(connection.id);
    if (known !== undefined) {
      return known;
    }

    const password = await askPassword(connection.name);
    if (password === undefined) {
      throw new Cancelled();
    }

    await this.connections.setPassword(connection.id, password, false);
    return password;
  }
}

export const errorsOf = (result: Result | undefined): string[] => (result?.diagnostics ?? []).filter(({ severity }) => severity === 'error').map(({ message }: Message) => message);

export const askPassword = (name: string) => vscode.window.showInputBox({ title: name, prompt: vscode.l10n.t('The password. PostgreSQL can accept an empty one.'), password: true, ignoreFocusOut: true });

/** Shows that something long goes on. The user can stop it, here or where it started. */
export const withProgress = <T>(title: string, action: (signal: AbortSignal, say: (message: string) => void) => Promise<T>, parent?: AbortSignal): Thenable<T> =>
  vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title, cancellable: true }, (progress, token) => {
    const controller = new AbortController();
    token.onCancellationRequested(() => controller.abort());
    return action(parent === undefined ? controller.signal : AbortSignal.any([controller.signal, parent]), message => progress.report({ message }));
  });
