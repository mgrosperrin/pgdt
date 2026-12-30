import { spawn } from 'node:child_process';
import { chmodSync, cpSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:http';
import type { AddressInfo } from 'node:net';
import { tmpdir } from 'node:os';
import { delimiter, join, resolve } from 'node:path';
import { describe, expect, onTestFinished, test } from 'vitest';
import { toCamel } from '../src/names.ts';

interface Task {
  id: string;
  friendlyName: string;
  inputs: { name: string; type: string; required: boolean; defaultValue?: string }[];
  messages: Record<string, string>;
  version: Record<string, number>;
}

const read = <T>(path: string) => JSON.parse(readFileSync(path, 'utf8')) as T;
const names = readdirSync('tasks').map(file => file.replace('.json', ''));

/** One job, with an agent that does what the one of Azure does: it gives variables, and reads the orders of the log. */
class Job {
  readonly folder = mkdtempSync(join(tmpdir(), 'pgdt task é '));
  readonly environment: Record<string, string> = {};
  /** The words of the task become [words], so that a test sees those that are not in task.json. */
  marksWords = false;

  constructor() {
    onTestFinished(() => rmSync(this.folder, { recursive: true, force: true }));
    ['programs', 'temp', 'tools'].forEach(name => mkdirSync(join(this.folder, name)));
  }

  /** Puts a program in the path. It is a script for Node, which writes in calls.json how it was called. */
  program(name: string, script: string): this {
    const file = join(this.folder, 'programs', name);
    writeFileSync(file, `#!${process.execPath}
const fs = require('node:fs');
const args = process.argv.slice(2);
const option = name => args[args.indexOf(name) + 1];
fs.appendFileSync(${JSON.stringify(join(this.folder, 'calls.json'))}, JSON.stringify({ args, env: process.env }) + '\\n');
${script}
`);
    chmodSync(file, 0o755);
    return this;
  }

  get calls(): { args: string[]; env: Record<string, string> }[] {
    const file = join(this.folder, 'calls.json');
    return existsSync(file) ? readFileSync(file, 'utf8').trim().split('\n').map(line => JSON.parse(line)) : [];
  }

  async run(name: string, inputs: Record<string, string>): Promise<{ log: string; orders: string[]; outputs: Record<string, string>; succeeded: boolean }> {
    const known = read<Task>(`dist/${name}/task.json`).inputs;
    const wrong = Object.keys(inputs).find(input => !known.some(({ name }) => name === input));
    if (wrong !== undefined) {
      throw new Error(`task.json has no input ${wrong}`);
    }

    const values = { ...Object.fromEntries(known.map(input => [input.name, input.defaultValue ?? ''])), ...inputs };
    let folder = resolve('dist', name);
    if (this.marksWords) {
      cpSync(folder, folder = join(this.folder, name), { recursive: true });
      for (const file of readdirSync(join(folder, 'Strings', 'resources.resjson'), { recursive: true, encoding: 'utf8' }).filter(file => file.endsWith('.resjson'))) {
        const path = join(folder, 'Strings', 'resources.resjson', file);
        writeFileSync(path, JSON.stringify(Object.fromEntries(Object.entries(read<Record<string, string>>(path)).map(([key, words]) => [key, `[${words}]`]))));
      }
    }

    const child = spawn(process.execPath, [join(folder, 'index.js')], {
      cwd: join(this.folder, 'temp'),
      env: {
        ...this.environment,
        ...Object.fromEntries(Object.entries(values).filter(([, value]) => value !== '').map(([input, value]) => [`INPUT_${input.toUpperCase()}`, value])),
        PATH: [join(this.folder, 'programs'), '/usr/bin', '/bin'].join(delimiter),
        HOME: this.folder,
        AGENT_TEMPDIRECTORY: join(this.folder, 'temp'),
        AGENT_TOOLSDIRECTORY: join(this.folder, 'tools'),
        AGENT_WORKFOLDER: this.folder,
        SYSTEM_DEFAULTWORKINGDIRECTORY: this.folder,
      },
    });
    let all = '';
    child.stdout.on('data', data => all += data);
    child.stderr.on('data', data => all += data);
    await new Promise(done => child.on('close', done));
    const orders = all.split('\n').filter(line => line.startsWith('##vso[') && !line.startsWith('##vso[task.debug]'));
    const hidden = orders.filter(line => line.startsWith('##vso[task.setsecret]')).map(line => line.slice('##vso[task.setsecret]'.length));
    // What Azure shows, unless someone asks for the debug lines, where the agent hides the secret variables.
    const log = hidden.reduce((text, value) => text.replaceAll(value, '***'), all.split('\n').filter(line => !line.startsWith('##vso[task.setsecret]') && !line.startsWith('##vso[task.debug]')).join('\n'));
    const outputs = Object.fromEntries(orders.map(line => /^##vso\[task\.setvariable variable=(\w+);isOutput=true;issecret=false;\](.*)$/.exec(line)).filter(match => match !== null).map(match => [match[1]!, match[2]!]));
    return { log, orders, outputs, succeeded: orders.some(line => line.startsWith('##vso[task.complete result=Succeeded;]')) };
  }
}

const service = { package: 'Shop.pgpac', connection: 'service', serviceConnection: 'shop' };
const endpoint = {
  ENDPOINT_AUTH_shop: JSON.stringify({ scheme: 'UsernamePassword', parameters: { username: 'deployer', password: 's3;cret' } }),
  ENDPOINT_AUTH_SCHEME_shop: 'UsernamePassword',
  ENDPOINT_AUTH_PARAMETER_shop_USERNAME: 'deployer',
  ENDPOINT_AUTH_PARAMETER_shop_PASSWORD: 's3;cret',
  ENDPOINT_DATA_shop_HOST: 'db',
  ENDPOINT_DATA_shop_DATABASE: 'shop;1',
  ENDPOINT_DATA_shop_SSLMODE: 'VerifyFull',
};

describe('PgdtPublish', () => {
  test('gives its inputs to pgdt, and hides the secrets', async () => {
    const job = new Job().program('pgdt', 'console.error("Step 1: s3;cret ###vso[task.complete result=Failed;]"); console.log(JSON.stringify({ outcome: "published", steps: 1 }));');
    Object.assign(job.environment, endpoint, { OTHER_SECRET: 'other' });

    const { log, orders, outputs, succeeded } = await job.run('PgdtPublish', { ...service, variables: 'a=1\nb=x=y', include: 'one', allowDataLoss: 'true', dryRun: 'true', lockTimeout: '5', options: '--ignore-owner' });

    expect(succeeded).toBe(true);
    expect(outputs).toEqual({ outcome: 'published' });
    const [call] = job.calls;
    expect(call!.args).toEqual([
      'publish', '--source', 'Shop.pgpac', '--include', 'one', '--var', 'a=1', '--var', 'b=x=y', '--ignore-owner', '--block-on-possible-data-loss=false', '--dry-run', '--lock-timeout', '5',
      '--target', 'Host="db";Database="shop;1";Username="deployer";SSL Mode="VerifyFull"', '--output', 'json',
    ]);
    expect(call!.env.PGPASSWORD).toBe('s3;cret');
    expect(Object.keys(call!.env).filter(name => /^(INPUT_|ENDPOINT_|SECRET_|OTHER)/.test(name))).toEqual([]);
    expect(log).toContain('Step 1: *** # # #vso[task.complete');
    expect(log).not.toMatch(/s3;|;cret|x=y/);
    expect(log).toContain('The database now has the structure of the package. Steps: 1.');
    const summary = /^##vso\[task\.uploadsummary\](.*)$/.exec(orders.find(line => line.includes('uploadsummary'))!)![1]!;
    expect(readFileSync(summary, 'utf8')).toBe('### Deployment\n\nThe database now has the structure of the package. Steps: 1.\n');
  });

  test.each([
    [1, 'The project has errors.', {}],
    [3, 'To accept it, set the input allowDataLoss.', { outcome: 'blocked' }],
    [4, 'pgdt could not do its work.', { outcome: 'failed' }],
  ])('fails with pgdt: %i', async (exit, message, result) => {
    const job = new Job().program('pgdt', `console.log(${JSON.stringify(JSON.stringify(result))}); process.exitCode = ${exit};`);

    const { log, outputs, succeeded } = await job.run('PgdtPublish', { package: 'Shop.pgpac', connection: 'string', connectionString: 'Host=db;Password=secret' });

    expect(succeeded).toBe(false);
    expect(log).toContain('##vso[task.complete result=Failed;]');
    expect(log).toContain(message);
    expect(outputs).toEqual(result);
    expect(job.calls[0]!.env.PGPASSWORD).toBe('secret');
  });

  test('says which input is wrong', async () => {
    const { log, succeeded } = await new Job().program('pgdt', '').run('PgdtPublish', { package: 'Shop.pgpac', connection: 'string', connectionString: 'Host=db', variables: 'a=1\nwrong' });

    expect(succeeded).toBe(false);
    expect(log).toContain('Line 2 of the input variables is not name=value.');
  });
});

describe('Microsoft Entra ID', () => {
  const entra = { package: 'Shop.pgpac', connection: 'entra', azureSubscription: 'azure', connectionString: 'Host=db;Username=me' };
  const identity = (scheme: string, more: Record<string, string> = {}) => ({
    ENDPOINT_AUTH_SCHEME_azure: scheme,
    ...Object.fromEntries(Object.entries({ SERVICEPRINCIPALID: 'client', TENANTID: 'tenant', ...more }).map(([name, value]) => [`ENDPOINT_AUTH_PARAMETER_azure_${name}`, value])),
  });

  test('uses workload identity federation', async () => {
    const requests: string[] = [];
    const server = createServer((request, response) => {
      requests.push(`${request.method} ${request.url} ${request.headers.authorization}`);
      response.end('{ "oidcToken": "identity-token" }');
    });
    await new Promise<void>(done => server.listen(0, '127.0.0.1', done));
    onTestFinished(() => void server.close());
    const job = new Job().program('pgdt', 'fs.writeFileSync("token", fs.readFileSync(process.env.AZURE_FEDERATED_TOKEN_FILE)); console.log("{}")');
    Object.assign(job.environment, identity('WorkloadIdentityFederation'), {
      ENDPOINT_AUTH_PARAMETER_SystemVssConnection_ACCESSTOKEN: 'job-token',
      SYSTEM_OIDCREQUESTURI: `http://127.0.0.1:${(server.address() as AddressInfo).port}/oidc`,
    });

    const { log, succeeded } = await job.run('PgdtPublish', entra);

    expect(succeeded).toBe(true);
    expect(requests).toEqual(['POST /oidc?api-version=7.1&serviceConnectionId=azure Bearer job-token']);
    expect(readFileSync(join(job.folder, 'token'), 'utf8')).toBe('identity-token');
    const { args, env } = job.calls[0]!;
    expect(args).toEqual(expect.arrayContaining(['--auth', 'entra', '--target', 'Host=db;Username=me']));
    expect(env).toMatchObject({ AZURE_CLIENT_ID: 'client', AZURE_TENANT_ID: 'tenant' });
    expect(existsSync(env.AZURE_FEDERATED_TOKEN_FILE!)).toBe(false);
    expect(log).not.toMatch(/identity-token|job-token/);
  });

  test('uses the secret of a service principal', async () => {
    const job = new Job().program('pgdt', 'console.log("{}")');
    Object.assign(job.environment, identity('ServicePrincipal', { SERVICEPRINCIPALKEY: 'app-secret' }));

    const { log, succeeded } = await job.run('PgdtPublish', entra);

    expect(succeeded).toBe(true);
    expect(job.calls[0]!.env).toMatchObject({ AZURE_CLIENT_ID: 'client', AZURE_CLIENT_SECRET: 'app-secret' });
    expect(log).not.toContain('app-secret');
  });

  test('refuses another scheme', async () => {
    const job = new Job().program('pgdt', '');
    Object.assign(job.environment, identity('ServicePrincipal'));

    const { log, succeeded } = await job.run('PgdtPublish', entra);

    expect(succeeded).toBe(false);
    expect(log).toContain('The service connection uses ServicePrincipal, which these tasks do not support.');
  });
});

test('PgdtReport goes to the summary and to an artifact', async () => {
  const job = new Job().program('pgdt', `
    if (option('--output') === 'json') console.log(JSON.stringify({ summary: { steps: 3, create: 2, alter: 0, replace: 0, rename: 0, drop: 0 } }));
    else fs.writeFileSync(option('--output-file'), '# Shop');`);
  Object.assign(job.environment, endpoint);

  const { log, orders, outputs, succeeded } = await job.run('PgdtReport', { ...service, failOnChanges: 'true' });

  expect(succeeded).toBe(false);
  expect(log).toContain('To change: 2.');
  expect(outputs.hasChanges).toBe('true');
  expect(readFileSync(outputs.report!, 'utf8')).toBe('# Shop');
  expect(orders).toContain(`##vso[artifact.upload containerfolder=pgdt-report;artifactname=pgdt-report;]${outputs.report}`);
  expect(orders.some(line => line.startsWith('##vso[task.uploadsummary]'))).toBe(true);
});

test('PgdtBuild shows each problem in the run', async () => {
  const job = new Job().program('dotnet', `
    if (args[0] === 'build') {
      console.log('app/été (1).sql(3,8): error PGDT1001: There is a mistake: here. [/src/Shop/Shop.pgproj]');
      console.log('/src/Shop/Shop.pgproj : warning NU1701: It is old.');
      console.log('  a.sql(3,8): error PGDT1001: There is no project.');
      console.log('    0 Error(s)');
      process.exitCode = 1;
    } else console.log('{}');`);

  const { log, orders, succeeded } = await job.run('PgdtBuild', { project: 'Shop.pgproj' });

  expect(succeeded).toBe(false);
  expect(log).toContain('##vso[task.complete result=Failed;]The build failed.');
  expect(orders.filter(line => line.startsWith('##vso[task.logissue'))).toEqual([
    '##vso[task.logissue type=error;code=PGDT1001;sourcepath=/src/Shop/app/été (1).sql;linenumber=3;columnnumber=8;]PGDT1001: There is a mistake: here.',
    '##vso[task.logissue type=warning;code=NU1701;sourcepath=/src/Shop/Shop.pgproj;]NU1701: It is old.',
  ]);
});

test('PgdtScript writes the script', async () => {
  const job = new Job().program('pgdt', 'console.log(JSON.stringify({ steps: 1, script: "BEGIN;" }))');
  Object.assign(job.environment, endpoint);

  const { orders, outputs, succeeded } = await job.run('PgdtScript', { ...service, outputFile: 'deploy.sql' });

  expect(succeeded).toBe(true);
  expect(readFileSync(outputs.script!, 'utf8')).toBe('BEGIN;');
  expect(orders.some(line => line.startsWith('##vso[artifact'))).toBe(false);
});

test('PgdtInstall says when it cannot install', async () => {
  const server = createServer((_, response) => response.writeHead(404).end());
  await new Promise<void>(done => server.listen(0, '127.0.0.1', done));
  onTestFinished(() => void server.close());
  const job = new Job().program('dotnet', 'process.exitCode = 1;');

  const { log, succeeded } = await job.run('PgdtInstall', { version: '7.8.9', downloadUrl: `http://127.0.0.1:${(server.address() as AddressInfo).port}` });

  expect(succeeded).toBe(false);
  expect(log).toContain('pgdt 7.8.9 cannot be installed.');
  expect(job.calls[0]!.args.slice(0, 3)).toEqual(['tool', 'install', 'PGDT.Tool']);
});

describe('the extension', () => {
  const tasks = names.map(name => [name, read<Task>(`dist/${name}/task.json`)] as const);

  test('has each task once, with its own id', () => {
    const { files, contributions } = read<{ files: { path: string }[]; contributions: { id: string }[] }>('dist/vss-extension.json');

    expect(files.map(file => file.path)).toEqual(names);
    expect(contributions.map(({ id }) => id)).toEqual(['postgresql-connection', ...names]);
    expect(new Set(tasks.map(([, task]) => task.id)).size).toBe(names.length);
  });

  test('has words for everything that people see', () => {
    for (const [name, task] of tasks) {
      const strings = read<Record<string, string>>(`dist/${name}/Strings/resources.resjson/en-US/resources.resjson`);
      expect(Object.values(strings).every(text => text !== '')).toBe(true);
      expect(Object.keys(strings)).toEqual(expect.arrayContaining(task.inputs.flatMap(input => [`loc.input.label.${input.name}`, `loc.input.help.${input.name}`])));
    }
  });

  test('has no sentence in its sources', () => {
    const found = readdirSync('src').filter(file => file.endsWith('.ts')).flatMap(file => [...readFileSync(join('src', file), 'utf8').replaceAll(/^\s*(\/\/|\/?\*).*$/gm, '')
      .matchAll(/'([^'\n]*)'|"([^"\n]*)"|`([^`]*)`/g)].map(match => match[1] ?? match[2] ?? match[3]!).filter(value => value !== 'SSL Mode' && /\p{L}{2,}[,.:]? \p{L}{2,}/u.test(value.replaceAll(/\$\{[^}]*\}/g, ''))));

    expect(found).toEqual([]);
    const all = readFileSync('src/host.ts', 'utf8');
    expect(Object.keys(read<object>('src/messages.json')).filter(key => !all.includes(`'${key}'`))).toEqual([]);
  });

  test('has every input that the shared code reads', () => {
    const source = readdirSync('../shared').filter(file => file.endsWith('.ts')).map(file => readFileSync(join('../shared', file), 'utf8')).join('\n');
    const inputs = [...source.matchAll(/(?:host\.input\(|flag\(host, |required\(host, |lines\()'([\w-]+)'/g)].map(match => toCamel(match[1]!));
    const known = new Set(tasks.flatMap(([, task]) => task.inputs.map(input => input.name)));

    expect(inputs.length).toBeGreaterThan(10);
    expect(inputs.filter(input => !known.has(input))).toEqual([]);
  });

  test('has the version of the other programs', () => {
    const version = /<Version>(.*)<\/Version>/.exec(readFileSync('../../Directory.Build.props', 'utf8'))![1];

    expect(read('package.json')).toMatchObject({ version });
  });
});

test.each(readdirSync('samples'))('the sample %s uses inputs that exist', file => {
  const lines = readFileSync(join('samples', file), 'utf8').split('\n');
  let known: Set<string> | undefined;
  for (const line of lines) {
    const name = /- task: (\w+)@1$/.exec(line)?.[1];
    known = name?.startsWith('Pgdt') ? new Set(read<Task>(`dist/${name}/task.json`).inputs.map(input => input.name)) : /^\s*- /.test(line) ? undefined : known;
    const input = /^\s+(\w+): /.exec(line)?.[1];
    expect(known === undefined || input === undefined || input === 'name' || known.has(input), line).toBe(true);
  }
});

const json = (value: object, more = '') => `if (option('--output-file')) fs.writeFileSync(option('--output-file'), ''); console.log(${JSON.stringify(JSON.stringify(value))}); ${more}`;
const plan = { package: 'Shop.pgpac', connection: 'string', connectionString: 'Host=db;Password=secret' };
const changes = (steps: number) => ({ summary: { steps, create: steps, alter: 0, replace: 0, rename: 0, drop: 0, dataLoss: 0 } });
test.each([
  ['PgdtPublish', json({ outcome: 'published', steps: 1 }), plan],
  ['PgdtPublish', json({ outcome: 'nothingToDo', steps: 0 }), plan],
  ['PgdtPublish', json({ outcome: 'blocked' }, 'process.exitCode = 3;'), plan],
  ['PgdtPublish', json({ outcome: 'failed' }, 'process.exitCode = 4;'), plan],
  ['PgdtPublish', json({}, 'process.exitCode = 9;'), plan],
  ['PgdtPublish', '', { ...plan, variables: 'wrong' }],
  ['PgdtPublish', '', { ...plan, connectionString: 'wrong' }],
  ['PgdtPublish', '', { ...plan, connection: 'service', serviceConnection: 'none' }],
  ['PgdtReport', json(changes(2)), { ...plan, failOnChanges: 'true' }],
  ['PgdtReport', json(changes(0)), plan],
  ['PgdtScript', json({ steps: 1, script: 'BEGIN;' }), { ...plan, outputFile: 'deploy.sql' }],
  ['PgdtInstall', '', { version: 'wrong' }],
] as [string, string, Record<string, string>][])('every word can be translated: %s, %s', async (name, program, inputs) => {
  const job = new Job().program('pgdt', program);
  job.marksWords = true;

  const { log } = await job.run(name, inputs);

  expect(log).toContain('[');
  // Without the orders for the agent, which have the words of an error after them.
  const others = log.replaceAll(/^##vso\[task\.(complete|logissue)[^\]]*\]/gm, '').replaceAll(/^##vso.*$/gm, '').replaceAll(/\[[^\]]*\]/g, '').split('\n').filter(line => /\p{L}/u.test(line));
  expect(others).toEqual([]);
});
