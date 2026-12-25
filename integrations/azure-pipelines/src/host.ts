import { writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import * as tl from 'azure-pipelines-task-lib/task.js';
import * as tools from 'azure-pipelines-tool-lib/tool.js';
import { HttpClient } from 'typed-rest-client/HttpClient.js';
import { type Connection, connectionFrom, useIdentity } from '../../shared/connection.ts';
import type { Host, Values } from '../../shared/host.ts';
import shared from '../../shared/messages.json' with { type: 'json' };
import own from './messages.json' with { type: 'json' };
import { type Key, order, toCamel } from './names.ts';

const messages = { ...shared, ...own };

/** The words come from task.json, or from its translation. They get their values in the order of the English text. */
export const text = (key: Key, values: Values = {}): string => tl.loc(toCamel(key), ...order(messages[key].text).map(name => values[name]));

const temporary = tl.getVariable('Agent.TempDirectory') ?? '.';
let hasProblems = false;

/** A line of MSBuild: a file with maybe a place in it, what is wrong, and the project. */
const problem = /^\s*(\S.*?)\s*(?:\((\d+)(?:,(\d+))?[,\d]*\))?\s*:\s+(error|warning)\s+([a-zA-Z]+\d+):\s*(.*?)(?:\s+\[([^\]]*)\])?$/;

export const azure: Host = {
  temporary,
  input: name => (tl.getInput(toCamel(name)) ?? '').trim(),
  nameOf: toCamel,
  text,
  // Azure hides whole lines, so each line is a secret.
  secret: value => value.split(/\r?\n/).filter(line => line.trim() !== '').forEach(line => tl.setSecret(line)),
  info: message => console.log(message),
  open: () => ({
    line(line) {
      // An order to the agent starts with ##vso[, and a color with ##[.
      console.log(line.replaceAll(/#(?=#)/g, '# '));
      const [, file, row, column, severity, code, message, project] = (hasProblems && problem.exec(line)) || [];
      // pgdt says problems too, without a project: MSBuild already did.
      if (message !== undefined && (project !== undefined || row === undefined)) {
        tl.logIssue(severity === 'error' ? tl.IssueType.Error : tl.IssueType.Warning, `${code}: ${message}`, resolve(dirname(project ?? file!), file!), Number(row) || undefined, Number(column) || undefined, code);
      }
    },
    close: () => {},
  }),
  showProblems: () => void (hasProblems = true),
  output(name, value) {
    tl.setVariable(toCamel(name), value, false, true);
    if (name === 'sarif') {
      // The extensions that show SARIF files look in this artifact.
      tl.uploadArtifact('CodeAnalysisLogs', value, 'CodeAnalysisLogs');
    }
  },
  async summary(markdown) {
    // The name of the file is the title of the summary.
    const file = join(temporary, `pgdt-${process.pid}.md`);
    writeFileSync(file, markdown);
    tl.uploadSummary(file);
  },
  upload: async (artifact, file) => tl.uploadArtifact(artifact, file, artifact),
  connect,
  tools: {
    addPath: folder => tools.prependPath(folder),
    find: version => tools.findLocalTool('pgdt', version) ?? '',
    async download(url) {
      try {
        return await tools.downloadTool(url);
      } catch (error) {
        if ((error as { httpStatusCode?: number }).httpStatusCode === 404) {
          return null;
        }

        throw error;
      }
    },
    install: async (archive, version) => await tools.cacheDir(await tools.extractTar(archive), 'pgdt', version),
  },
};

async function connect(): Promise<Connection> {
  const kind = azure.input('connection');
  if (kind === 'service') {
    const id = tl.getInput('serviceConnection', true)!;
    const parts = Object.entries({
      Host: tl.getEndpointDataParameter(id, 'host', true),
      Port: tl.getEndpointDataParameter(id, 'port', true),
      Database: tl.getEndpointDataParameter(id, 'database', true),
      Username: tl.getEndpointAuthorizationParameter(id, 'username', true),
      'SSL Mode': tl.getEndpointDataParameter(id, 'sslMode', true),
    });
    // In quotes, a value can have a semicolon.
    const target = parts.filter(([, value]) => value).map(([name, value]) => `${name}="${value!.replaceAll('"', '""')}"`).join(';');
    return connectionFrom(azure, target, tl.getEndpointAuthorizationParameter(id, 'password', true) ?? '', false);
  }

  const result = connectionFrom(azure, azure.input('connection-string'), '', kind === 'entra');
  if (kind === 'entra') {
    await addIdentity(result, tl.getInput('azureSubscription', true)!);
  }

  return result;
}

/** pgdt gets the identity of the service connection, and exchanges it for a token of the database. */
async function addIdentity(connection: Connection, id: string): Promise<void> {
  const authorization = (name: string) => tl.getEndpointAuthorizationParameter(id, name, true) ?? '';
  const scheme = tl.getEndpointAuthorizationScheme(id, true) ?? '';
  if (scheme.toLowerCase() === 'managedserviceidentity') {
    return;
  }

  const [client, tenant] = [authorization('serviceprincipalid'), authorization('tenantid')];
  if (scheme.toLowerCase() === 'workloadidentityfederation') {
    useIdentity(azure, connection, client, tenant, () => getIdentityToken(id));
    return;
  }

  const secret = authorization('serviceprincipalkey');
  if (scheme.toLowerCase() !== 'serviceprincipal' || secret === '') {
    throw new Error(text('identity.scheme', { scheme }));
  }

  azure.secret(secret);
  connection.secrets.push(secret);
  Object.assign(connection.environment, { AZURE_CLIENT_ID: client, AZURE_TENANT_ID: tenant, AZURE_CLIENT_SECRET: secret });
}

async function getIdentityToken(id: string): Promise<string> {
  // An agent can have a proxy, which fetch does not know.
  const client = new HttpClient('pgdt', [], { proxy: tl.getHttpProxyConfiguration() ?? undefined });
  const response = await client.post(`${tl.getVariable('System.OidcRequestUri')}?api-version=7.1&serviceConnectionId=${encodeURIComponent(id)}`, '', {
    Authorization: `Bearer ${tl.getEndpointAuthorizationParameter('SystemVssConnection', 'AccessToken', false)}`,
    'Content-Type': 'application/json',
  });
  const token = response.message.statusCode === 200 ? (JSON.parse(await response.readBody()) as { oidcToken?: string }).oidcToken : undefined;
  if (!token) {
    throw new Error(text('identity.failed', { status: response.message.statusCode ?? 0 }));
  }

  azure.secret(token);
  return token;
}
