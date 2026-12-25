import { randomUUID } from 'node:crypto';
import { writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { DefaultArtifactClient } from '@actions/artifact';
import { addPath, getIDToken, getInput, info, setOutput, setSecret, summary } from '@actions/core';
import { cacheDir, downloadTool, extractTar, find, HTTPError } from '@actions/tool-cache';
import { type Connection, connectionFrom, useIdentity } from '../../integrations/shared/connection.ts';
import { format, type Host, type Values } from '../../integrations/shared/host.ts';
import shared from '../../integrations/shared/messages.json' with { type: 'json' };
import own from './messages.json' with { type: 'json' };

/** An error whose words are written for the person who runs the workflow. */
export class ActionError extends Error {
  constructor(key: keyof typeof own, values: Values = {}) {
    super(text(key, values));
  }
}

export const text = (key: keyof typeof own, values: Values = {}): string => format(own[key].text, values);

const temporary = process.env.RUNNER_TEMP ?? '.';

/** With the owner of actions/setup-dotnet, whose own matcher would show each problem a second time. */
const matchers = {
  problemMatcher: [
    {
      owner: 'csc',
      pattern: [{
        regexp: '^\\s*([^\\s].*)\\((\\d+)(?:,(\\d+)|,\\d+,\\d+)?\\):\\s+(error|warning)\\s+([a-zA-Z]+\\d+):\\s*(.*?)\\s+\\[(.*?)\\]$',
        file: 1, line: 2, column: 3, severity: 4, code: 5, message: 6, fromPath: 7,
      }],
    },
    {
      owner: 'pgdt-project',
      pattern: [{ regexp: '^\\s*([^\\s(][^(]*?)\\s*:\\s+(error|warning)\\s+([a-zA-Z]+\\d+):\\s*(.*?)(?:\\s+\\[(.*?)\\])?$', file: 1, severity: 2, code: 3, message: 4 }],
    },
  ],
};

export const github: Host = {
  temporary,
  // A password can start or end with a space.
  input: name => getInput(name, { trimWhitespace: name !== 'password' }),
  nameOf: input => input,
  text: (key, values = {}) => format(shared[key].text, values),
  info,
  output: setOutput,
  connect,
  // GitHub hides whole lines, so each line is a secret.
  secret: value => value.split(/\r?\n/).filter(line => line.trim() !== '').forEach(line => setSecret(line)),
  open() {
    const token = randomUUID();
    info(`::stop-commands::${token}`);
    return { line: info, close: () => info(`::${token}::`) };
  },
  async summary(markdown) {
    await summary.addRaw(markdown, true).write();
  },
  async upload(artifact, file) {
    await new DefaultArtifactClient().uploadArtifact(artifact, [file], dirname(file));
  },
  showProblems() {
    const file = join(temporary, 'pgdt-problems.json');
    writeFileSync(file, JSON.stringify(matchers));
    info(`::add-matcher::${file}`);
  },
  tools: {
    addPath,
    find: version => find('pgdt', version),
    async download(url) {
      try {
        return await downloadTool(url);
      } catch (error) {
        if (error instanceof HTTPError && error.httpStatusCode === 404) {
          return null;
        }

        throw error;
      }
    },
    install: async (archive, version) => await cacheDir(await extractTar(archive), 'pgdt', version),
  },
};

async function connect(): Promise<Connection> {
  const auth = getInput('auth') || 'password';
  const [client, tenant] = [getInput('azure-client-id'), getInput('azure-tenant-id')];
  if (auth !== 'password' && auth !== 'entra') {
    throw new ActionError('input.auth', { value: auth });
  }

  if ((client === '') !== (tenant === '') || (client !== '' && auth !== 'entra')) {
    throw new ActionError('input.entra');
  }

  const result = connectionFrom(github, getInput('connection'), github.input('password'), auth === 'entra');
  if (client !== '') {
    if (!process.env.ACTIONS_ID_TOKEN_REQUEST_URL) {
      throw new ActionError('input.permission');
    }

    useIdentity(github, result, client, tenant, () => getIDToken('api://AzureADTokenExchange'));
  }

  return result;
}
