import { chmodSync, rmSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { type Host, Problem } from './host.ts';

/** How to reach the database. */
export interface Connection {
  /** A connection string without a password, or an empty text for the target of the profile. */
  target: string;
  isEntra: boolean;
  environment: Record<string, string>;
  /** What must not be in a report, a comment or an artifact. */
  secrets: string[];
  /** Before each use: an identity token only lasts some minutes. */
  renew(): Promise<void>;
  close(): void;
}

const isPassword = (keyword: string) => ['password', 'pwd', 'psw', 'passwd'].includes(keyword.toLowerCase());

/** Takes the password out of a connection string, because the arguments of a program are visible to the whole machine. */
export function splitPassword(connection: string): { rest: string; password: string | undefined } {
  const kept: string[] = [];
  let password: string | undefined;
  let position = 0;
  for (let index = 0; index < connection.length;) {
    // A value is in quotes, where a doubled quote is one quote, or goes to the next semicolon.
    const part = /^\s*(?:;|([^=;]+)=\s*(?:"((?:[^"]|"")*)"|'((?:[^']|'')*)'|([^;"'][^;]*)?)\s*(?:;|$)|$)/.exec(connection.slice(index));
    position++;
    if (part === null) {
      throw new Problem('input.connection', { position });
    }

    const [whole, keyword, double, single, plain] = part;
    if (keyword !== undefined) {
      if (isPassword(keyword.trim())) {
        password = double?.replaceAll('""', '"') ?? single?.replaceAll("''", "'") ?? plain?.trim() ?? '';
      } else if (/(password|pwd|psw)\s*=/i.test(whole)) {
        // The password of a certificate, or the one of the user after a forgotten semicolon.
        throw new Problem('input.otherPassword', { position });
      } else {
        kept.push(whole.trim().replace(/\s*;$/, ''));
      }
    }

    index += Math.max(whole.length, 1);
  }

  return { rest: kept.join(';'), password };
}

/** A connection from a string and a password that can be apart. */
export function connectionFrom(host: Host, text: string, apart: string, isEntra: boolean): Connection {
  host.secret(text);
  const { rest, password: inside } = splitPassword(text);
  const password = apart || inside;
  const result: Connection = { target: rest, isEntra, environment: {}, secrets: [], renew: async () => {}, close: () => {} };
  if (password) {
    host.secret(password);
    result.secrets.push(password);
    result.environment.PGPASSWORD = password;
  }

  // pgdt wants a target, and then reads the variables of PostgreSQL for what it does not say.
  if (rest === '' && host.input('profile') === '' && process.env.PGHOST) {
    result.target = `Host=${process.env.PGHOST}`;
  }

  return result;
}

/** Gives pgdt an identity that it exchanges for a token of Microsoft Entra ID: there is no password to keep. */
export function useIdentity(host: Host, connection: Connection, client: string, tenant: string, getToken: () => Promise<string>): void {
  const file = join(host.temporary, `pgdt-identity-${process.pid}`);
  Object.assign(connection.environment, { AZURE_CLIENT_ID: client, AZURE_TENANT_ID: tenant, AZURE_FEDERATED_TOKEN_FILE: file });
  connection.renew = async () => {
    const token = await getToken();
    // Nobody else can read it, from the start.
    writeFileSync(file, '', { mode: 0o600 });
    chmodSync(file, 0o600);
    writeFileSync(file, token);
  };
  connection.close = () => rmSync(file, { force: true });
}
