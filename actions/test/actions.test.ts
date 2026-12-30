import { createHash, type BinaryLike } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { chmodSync, existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { createServer, type IncomingMessage } from 'node:http';
import type { AddressInfo } from 'node:net';
import { join } from 'node:path';
import { describe, expect, onTestFinished, test } from 'vitest';
import { splitPassword } from '../../integrations/shared/connection.ts';
import { Problem } from '../../integrations/shared/host.ts';
import { Job, shown } from './run.ts';

const connection = 'Host=db;Database=shop;Username=deployer;Password="s3;cret"';
const plan = { package: 'Shop.pgpac', connection };

/** Answers requests, and remembers them. */
async function serve(answer: (request: IncomingMessage, body: string) => { status?: number; body?: BinaryLike | object }): Promise<{ url: string; requests: { line: string; body: string; headers: IncomingMessage['headers'] }[] }> {
  const requests: { line: string; body: string; headers: IncomingMessage['headers'] }[] = [];
  const server = createServer(async (request, response) => {
    let body = '';
    for await (const part of request) {
      body += part;
    }

    requests.push({ line: `${request.method} ${request.url}`, body, headers: request.headers });
    const result = answer(request, body);
    response.writeHead(result.status ?? 200);
    response.end(Buffer.isBuffer(result.body) || typeof result.body === 'string' ? result.body : JSON.stringify(result.body ?? {}));
  });
  await new Promise<void>(done => server.listen(0, '127.0.0.1', done));
  onTestFinished(() => void server.close());
  return { url: `http://127.0.0.1:${(server.address() as AddressInfo).port}`, requests };
}

describe('a connection string', () => {
  test.each([
    ['Host=db;Database=shop', 'Host=db;Database=shop', undefined],
    [connection, 'Host=db;Database=shop;Username=deployer', 's3;cret'],
    [" Pwd = 'it''s' ; Host = db ;", 'Host = db', "it's"],
    ['PASSWORD=a=b"c;Host="a""b;c";;', 'Host="a""b;c"', 'a=b"c'],
    ['Password=;Host=db', 'Host=db', ''],
    ['', '', undefined],
  ])('%s', (value, rest, password) => expect(splitPassword(value)).toEqual({ rest, password }));

  test.each([
    ['Host', 'input.connection', 1],
    ['Host=db;Password="open', 'input.connection', 2],
    ['Host="db" Password=secret', 'input.connection', 1],
    ['=x', 'input.connection', 1],
    ['Port=1;Host=db Password=secret', 'input.otherPassword', 2],
    ['Host=db;SSL Password=secret', 'input.otherPassword', 2],
  ])('refuses %s without showing it', (value, key, position) => {
    expect(() => splitPassword(value)).toThrow(expect.objectContaining(new Problem(key as 'input.connection', { position })));
  });
});

describe('publish', () => {
  test('gives its inputs to pgdt, and hides the secrets', async () => {
    const job = new Job().program('pgdt', 'console.error("Step 1: s3;cret"); console.log(JSON.stringify({ outcome: "published", steps: 1 }));');
    job.environment.OTHER_SECRET = 'other';
    job.environment.PGSSLMODE = 'Require';

    const { code, log, outputs, summary } = await job.run('publish', {
      ...plan, profile: 'prod.json', variables: 'a=1\n b=x=y z \n', include: 'one\ntwo', exclude: 'three', 'lock-timeout': '5', options: '--ignore-owner\n--exclude-schemas=audit', 'allow-data-loss': 'true', 'dry-run': 'true',
    });

    expect(code).toBe(0);
    expect(outputs).toEqual({ outcome: 'published' });
    expect(summary).toContain('The database now has the structure of the package. Steps: 1.');
    const [call] = job.calls;
    expect(call!.args).toEqual([
      'publish', '--source', 'Shop.pgpac', '--profile', 'prod.json', '--include', 'one', '--include', 'two', '--exclude', 'three', '--var', 'a=1', '--var', 'b=x=y z',
      '--ignore-owner', '--exclude-schemas=audit', '--block-on-possible-data-loss=false', '--dry-run', '--lock-timeout', '5', '--target', 'Host=db;Database=shop;Username=deployer', '--output', 'json',
    ]);
    expect(call!.env).toMatchObject({ PGPASSWORD: 's3;cret', PGSSLMODE: 'Require' });
    expect(Object.keys(call!.env).filter(name => /^(INPUT_|ACTIONS_|OTHER)/.test(name))).toEqual([]);
    // Nothing that pgdt says is an order for GitHub.
    expect(shown(log)).toMatch(/^::stop-commands::(\S+)\nStep 1: \*\*\*\n::\1::$/m);
    expect(shown(log)).not.toMatch(/s3|cret|Host=db|x=y/);
  });

  test.each([
    [1, 'The project has errors.', {}],
    [3, 'would destroy data', { outcome: 'blocked' }],
    [4, 'pgdt could not do its work.', { outcome: 'failed' }],
    [9, 'pgdt stopped with the code 9.', {}],
  ])('fails with pgdt: %i', async (exit, message, result) => {
    const job = new Job().program('pgdt', `console.log(${JSON.stringify(JSON.stringify(result))}); process.exitCode = ${exit};`);

    const { code, log, outputs } = await job.run('publish', plan);

    expect(code).toBe(1);
    expect(log).toContain(`::error::`);
    expect(log).toContain(message);
    expect(outputs).toEqual(result);
  });

  test.each([
    [{ 'dry-run': 'yes' }, 'The input dry-run cannot be "yes"'],
    [{ variables: 'a=1\nsecret' }, 'Line 2 of the input variables'],
    [{ options: 'Shop.pgpac' }, 'Line 1 of the input options'],
    [{ auth: 'azure' }, 'Write password or entra.'],
    [{ package: '' }, 'The input package is empty.'],
    [{ auth: 'entra', 'azure-client-id': 'a' }, 'The inputs azure-client-id and azure-tenant-id go together'],
    [{ auth: 'entra', 'azure-client-id': 'a', 'azure-tenant-id': 'b' }, 'Add the permission id-token: write'],
    [{ version: '1.2' }, 'The input version cannot be "1.2"'],
  ])('refuses a wrong input: %j', async (inputs, message) => {
    const job = new Job().program('pgdt', '');

    const { code, log } = await job.run('publish', { ...plan, ...inputs });

    expect(code).toBe(1);
    expect(log).toContain(message);
    expect(job.calls).toEqual([]);
  });

  test('gets an identity from GitHub for Microsoft Entra ID', async () => {
    const github = await serve(() => ({ body: { value: 'identity-token' } }));
    const job = new Job().program('pgdt', 'fs.writeFileSync("token", fs.readFileSync(process.env.AZURE_FEDERATED_TOKEN_FILE)); console.log("{}")');
    Object.assign(job.environment, { ACTIONS_ID_TOKEN_REQUEST_URL: `${github.url}/token?v=1`, ACTIONS_ID_TOKEN_REQUEST_TOKEN: 'request-token', AZURE_CONFIG_DIR: '/azure' });

    const { code, log } = await job.run('publish', { package: 'Shop.pgpac', connection: 'Host=db', auth: 'entra', 'azure-client-id': 'client', 'azure-tenant-id': 'tenant' });

    expect(code).toBe(0);
    expect(github.requests[0]!.line).toBe('GET /token?v=1&audience=api%3A%2F%2FAzureADTokenExchange');
    expect(job.read('token')).toBe('identity-token');
    const { args, env } = job.calls[0]!;
    expect(args).toEqual(expect.arrayContaining(['--auth', 'entra']));
    expect(env).toMatchObject({ AZURE_CLIENT_ID: 'client', AZURE_TENANT_ID: 'tenant', AZURE_CONFIG_DIR: '/azure' });
    expect(env.ACTIONS_ID_TOKEN_REQUEST_TOKEN).toBeUndefined();
    expect(existsSync(env.AZURE_FEDERATED_TOKEN_FILE!)).toBe(false);
    expect(shown(log)).not.toContain('identity-token');
  });
});

describe('report', () => {
  const pgdt = (count: number, markdown = '# Shop\\n\\nWith s3;cret.') => `
    if (option('--output') === 'json') console.log(JSON.stringify({ summary: { steps: 9, create: ${count}, alter: 0, replace: 0, rename: 0, drop: 0, dataLoss: 0 } }));
    else fs.writeFileSync(option('--output-file'), "${markdown}");`;

  test('goes to the summary without secrets, and can fail', async () => {
    const job = new Job().program('pgdt', pgdt(2));

    const { code, log, outputs, summary } = await job.run('report', { ...plan, 'fail-on-changes': 'true' });

    expect(code).toBe(1);
    expect(log).toContain('To change: 2.');
    expect(log).toContain('::error::The database does not have the structure of the package.');
    expect(outputs['has-changes']).toBe('true');
    expect(summary.trim()).toBe('# Shop\n\nWith ***.');
    expect(readFileSync(outputs.report!, 'utf8')).toBe('# Shop\n\nWith ***.');
  });

  test('says nothing when there is nothing to deploy', async () => {
    const { code, outputs } = await new Job().program('pgdt', pgdt(0)).run('report', { ...plan, 'fail-on-changes': 'true' });

    expect(code).toBe(0);
    expect(outputs['has-changes']).toBe('false');
  });

  test('says why a deployment cannot run', async () => {
    const { code, log, outputs, summary } = await new Job().program('pgdt', `${pgdt(1)} process.exitCode = 4;`).run('report', plan);

    expect(code).toBe(1);
    expect(log).toContain('pgdt could not do its work.');
    expect(summary).toContain('# Shop');
    expect(Object.keys(outputs)).toEqual(['report']);
  });

  const marker = '<!-- pgdt-report shop-prod -->';
  const others = Array.from({ length: 100 }, (_, id) => ({ id, body: `${marker} from a person`, user: { type: 'User' } }));
  test.each([
    ['a new comment', undefined, [], 'POST /repos/o/r/issues/7/comments'],
    ['the comment of the last run', undefined, [{ id: 200, body: `${marker}\nold`, user: { type: 'Bot' } }], 'PATCH /repos/o/r/issues/comments/200'],
    ['the comment of a person', 'me', [{ id: 200, body: `${marker}\nold`, user: { type: 'Bot' } }, { id: 201, body: `${marker}\nold`, user: { type: 'User', login: 'me' } }], 'PATCH /repos/o/r/issues/comments/201'],
  ])('writes %s', async (_, login, own, line) => {
    const github = await serve(request => request.url === '/user' ? (login ? { body: { login } } : { status: 403 }) : { body: request.url!.endsWith('page=1') ? others : own });
    const job = new Job().program('pgdt', pgdt(1, `# Shop\\n${'a line\\n'.repeat(10_000)}`));
    writeFileSync(join(job.folder, 'event.json'), JSON.stringify({ pull_request: { number: 7 } }));
    Object.assign(job.environment, { GITHUB_EVENT_PATH: join(job.folder, 'event.json'), GITHUB_API_URL: github.url, GITHUB_REPOSITORY: 'o/r', GITHUB_SERVER_URL: 'https://github.example', GITHUB_RUN_ID: '9' });

    const { code, log } = await job.run('report', { ...plan, comment: 'true', 'comment-id': 'shop prod', 'github-token': 'gh-token' });

    expect(code).toBe(0);
    const last = github.requests.at(-1)!;
    expect(last.line).toBe(line);
    expect(last.headers.authorization).toBe('Bearer gh-token');
    const { body } = JSON.parse(last.body) as { body: string };
    expect(body.startsWith(`${marker}\n# Shop\na line`)).toBe(true);
    expect(body).toMatch(/a line\n\nThe report is too long .*https:\/\/github\.example\/o\/r\/actions\/runs\/9$/);
    expect(body.length).toBeLessThan(65_536);
    expect(shown(log)).not.toContain('gh-token');
  });

  test('does not fail when it cannot write a comment', async () => {
    const github = await serve(() => ({ status: 403 }));
    const job = new Job().program('pgdt', pgdt(1));
    writeFileSync(join(job.folder, 'event.json'), JSON.stringify({ pull_request: { number: 7 } }));
    Object.assign(job.environment, { GITHUB_EVENT_PATH: join(job.folder, 'event.json'), GITHUB_API_URL: github.url, GITHUB_REPOSITORY: 'o/r' });

    const { code, log } = await job.run('report', { ...plan, comment: 'true', 'github-token': 'gh-token' });

    expect(code).toBe(0);
    expect(log).toContain('::warning::The comment could not be written: GitHub answered 403.');
  });
});

test.each([
  [{}, { PGHOST: 'pg' }, ['--target', 'Host=pg']],
  [{ profile: 'prod.json' }, { PGHOST: 'pg', SHOP: 'Host=shop' }, []],
])('the target can come from the job: %j', async (inputs, environment, target) => {
  const job = new Job().program('pgdt', 'console.log("{}")');
  writeFileSync(join(job.folder, 'prod.json'), '{ "connection": "SHOP" }');
  Object.assign(job.environment, environment, { OTHER: 'other' });

  await job.run('publish', { package: 'Shop.pgpac', ...inputs });

  const { args, env } = job.calls[0]!;
  expect(args.slice(args.indexOf('--source') + 2).filter(arg => arg !== '--profile' && arg !== 'prod.json')).toEqual([...target, '--output', 'json']);
  expect(env.SHOP).toBe('SHOP' in environment ? environment.SHOP : undefined);
  expect(env.OTHER).toBeUndefined();
});

test('a project gets the variables of the job, for a private feed', async () => {
  const job = new Job().program('pgdt', 'console.log("{}")');
  job.environment.FEED_TOKEN = 'feed';

  await job.run('publish', { ...plan, package: 'Shop/Shop.pgproj' });

  expect(job.calls[0]!.env).toMatchObject({ FEED_TOKEN: 'feed' });
  expect(Object.keys(job.calls[0]!.env).filter(name => /^(INPUT_|ACTIONS_)/.test(name))).toEqual([]);
});

test('script writes the file', async () => {
  const job = new Job().program('pgdt', 'console.log(JSON.stringify({ steps: 2, script: "BEGIN;" }));');

  const { code, log, outputs } = await job.run('script', { ...plan, 'output-file': 'sql/deploy.sql' });

  expect(code).toBe(0);
  expect(outputs).toEqual({ script: join(job.folder, 'sql/deploy.sql') });
  expect(job.read('sql/deploy.sql')).toBe('BEGIN;');
  expect(log).toContain('Script: ');
});

describe('build', () => {
  const dotnet = (exit: number) => `
    if (args[0] === 'build') { console.log('a.sql(1,2): error X1: wrong [p]\\n  a.sql(1,2): error X1: wrong [p]'); process.exitCode = ${exit}; }
    if (args[0] === 'msbuild') console.log(JSON.stringify({ Properties: { TargetPath: process.cwd() + '/Shop.pgpac', PgdtBuildManifest: 'obj/Release/Shop.build.json' } }));
    if (args[0] === 'pack') fs.writeFileSync(option('--output') + '/Shop.1.0.0.nupkg', '');`;

  const create = (exit: number) => {
    const job = new Job().program('dotnet', dotnet(exit)).program('pgdt', 'fs.copyFileSync(option("--manifest"), "manifest.json"); console.log("sarif"); process.exitCode = 1;');
    mkdirSync(join(job.folder, 'Shop/obj/Release'), { recursive: true });
    writeFileSync(join(job.folder, 'Shop/obj/Release/Shop.build.json'), '{ "schemaVersion": 1, "output": "Shop.pgpac" }');
    job.environment.FEED_TOKEN = 'feed';
    return job;
  };

  test('makes the packages', async () => {
    const job = create(0);

    const { code, outputs } = await job.run('build', { project: 'Shop/Shop.pgproj', pack: 'true' });

    expect(code).toBe(0);
    expect(outputs).toEqual({ package: join(job.folder, 'Shop.pgpac'), 'nuget-package': expect.stringMatching(/Shop\.1\.0\.0\.nupkg$/) });
    expect(job.calls.map(call => call.args[0])).toEqual(['build', 'msbuild', 'pack']);
    expect(job.calls[0]!.env.FEED_TOKEN).toBe('feed');
    expect(Object.keys(job.calls[0]!.env).filter(name => /^(INPUT_|ACTIONS_)/.test(name))).toEqual([]);
  });

  test('gives the problems of a project that does not build', async () => {
    const job = create(1);

    const { code, log, outputs } = await job.run('build', { project: 'Shop/Shop.pgproj', sarif: 'true' });

    expect(code).toBe(1);
    expect(log).toContain('::error::The build failed.');
    expect(log.split('error X1').length).toBe(2);
    expect(Object.keys(outputs)).toEqual(['sarif']);
    expect(readFileSync(outputs.sarif!, 'utf8')).toBe('sarif\n');
    expect(job.calls.at(-1)!.args).toEqual(['compile', '--manifest', join(job.folder, 'Shop/obj/Release/Shop.build.json.sarif.json'), '--output', 'sarif']);
    // The package of the build stays as it is.
    expect(JSON.parse(job.read('manifest.json'))).toEqual({ schemaVersion: 1, output: expect.stringMatching(/unused\.pgpac$/) });
    expect(readdirSync(join(job.folder, 'Shop/obj/Release'))).toEqual(['Shop.build.json']);
  });

  test('shows each problem in the pull request', async () => {
    const job = create(0);
    const { log } = await job.run('build', { project: 'Shop/Shop.pgproj' });
    const file = /::add-matcher::(.*)/.exec(log)![1]!;
    const { problemMatcher } = JSON.parse(readFileSync(file, 'utf8')) as { problemMatcher: { pattern: [{ regexp: string }] }[] };
    const read = (line: string) => problemMatcher.map(({ pattern: [{ regexp }] }) => new RegExp(regexp).exec(line)?.slice(1));

    expect(read('/src/Shop/été (1).sql(3,8): error PGDT1001: There is a mistake: here. [/src/Shop/Shop.pgproj]'))
      .toEqual([['/src/Shop/été (1).sql', '3', '8', 'error', 'PGDT1001', 'There is a mistake: here.', '/src/Shop/Shop.pgproj'], undefined]);
    expect(read('/src/Shop/Shop.pgproj : error NU1101: Unable to find it.')).toEqual([undefined, ['/src/Shop/Shop.pgproj', 'error', 'NU1101', 'Unable to find it.', undefined]]);
    expect(read('    0 Error(s)')).toEqual([undefined, undefined]);
  });
});

describe('setup-pgdt', () => {
  const version = '7.8.9';
  const platform = `linux-${process.arch}`;
  function release(job: Job): Buffer {
    const folder = join(job.folder, 'release');
    mkdirSync(folder);
    writeFileSync(join(folder, 'pgdt'), '#!/bin/sh\necho installed\n');
    chmodSync(join(folder, 'pgdt'), 0o755);
    execFileSync('tar', ['-czf', join(job.folder, 'release.tar.gz'), '-C', folder, '.']);
    return readFileSync(join(job.folder, 'release.tar.gz'));
  }

  test('installs a release once', async () => {
    const job = new Job().program('pgdt', '');
    const archive = release(job);
    const github = await serve(request => request.url!.endsWith('SHA256SUMS')
      ? { body: `${'0'.repeat(64)}  pgdt-win-x64.tar.gz\n${createHash('sha256').update(archive).digest('hex')}  pgdt-${platform}.tar.gz\n` } : { body: archive });

    const { code, outputs } = await job.run('setup-pgdt', { version: `v${version}`, 'download-url': github.url });
    const again = await job.run('setup-pgdt', { version, 'download-url': github.url });

    expect(code).toBe(0);
    expect(github.requests.map(request => request.line).sort()).toEqual([`GET /v${version}/SHA256SUMS`, `GET /v${version}/pgdt-${platform}.tar.gz`]);
    expect(execFileSync(outputs.path!, { encoding: 'utf8' })).toBe('installed\n');
    expect(job.read('path')).toContain(join('cache', 'pgdt', version));
    expect(again.outputs).toEqual(outputs);
  });

  test('refuses a file that is not the one of the release', async () => {
    const job = new Job().program('dotnet', '');
    const archive = release(job);
    const github = await serve(request => request.url!.endsWith('SHA256SUMS') ? { body: `${'0'.repeat(64)}  pgdt-${platform}.tar.gz\n` } : { body: archive });

    const { code, log } = await job.run('setup-pgdt', { version, 'download-url': github.url });

    expect(code).toBe(1);
    expect(log).toContain('its checksum is wrong');
    expect(job.calls).toEqual([]);
    expect(readdirSync(join(job.folder, 'cache'))).toEqual([]);
  });

  test.each([[0, 0], [1, 1]])('uses the .NET tool when the release has no program: %i', async (exit, expected) => {
    const github = await serve(() => ({ status: 404 }));
    const job = new Job().program('dotnet', `process.exitCode = ${exit};`);

    const { code } = await job.run('setup-pgdt', { version, 'download-url': github.url });

    expect(code).toBe(expected);
    expect(job.calls[0]!.args.slice(0, 5)).toEqual(['tool', 'install', 'PGDT.Tool', '--version', version]);
  });
});

describe('the sources', () => {
  const folders = ['src', '../integrations/shared'];
  const sources = folders.flatMap(folder => readdirSync(folder).filter(file => file.endsWith('.ts')).map(file => [file, readFileSync(join(folder, file), 'utf8')] as const));
  const messages = folders.flatMap(folder => Object.keys(JSON.parse(readFileSync(join(folder, 'messages.json'), 'utf8')) as object));

  test('have no sentence: it goes in messages.json', () => {
    const found = sources.flatMap(([file, source]) => [...source.replaceAll(/^\s*(\/\/|\/?\*).*$/gm, '').replaceAll(/\s\/\/ .*$/gm, '')
      .matchAll(/'([^'\n]*)'|"([^"\n]*)"|`([^`]*)`/g)].map(match => match[1] ?? match[2] ?? match[3]!)
      .filter(value => /\p{L}{2,}[,.:]? \p{L}{2,}/u.test(value.replaceAll(/\$\{[^}]*\}/g, ''))).map(value => `${file}: ${value}`));

    expect(found).toEqual([]);
  });

  test('use each message', () => {
    const all = sources.map(([, source]) => source).join('\n');

    expect(messages.filter(key => !all.includes(`'${key}'`))).toEqual([]);
  });

  test('have the version of the other programs', () => {
    const version = /<Version>(.*)<\/Version>/.exec(readFileSync('../Directory.Build.props', 'utf8'))![1];

    expect(JSON.parse(readFileSync('package.json', 'utf8'))).toMatchObject({ version });
  });
});

const json = (value: object, more = '') => `if (option('--output-file')) fs.writeFileSync(option('--output-file'), ''); console.log(${JSON.stringify(JSON.stringify(value))}); ${more}`;
const changes = (steps: number) => ({ summary: { steps, create: steps, alter: 0, replace: 0, rename: 0, drop: 0, dataLoss: 0 } });
test.each([
  ['publish', json({ outcome: 'published', steps: 1 }), plan],
  ['publish', json({ outcome: 'published', steps: 1 }), { ...plan, 'dry-run': 'true' }],
  ['publish', json({ outcome: 'nothingToDo', steps: 0 }), plan],
  ['publish', json({ outcome: 'blocked' }, 'process.exitCode = 3;'), plan],
  ['publish', json({ outcome: 'failed' }, 'process.exitCode = 4;'), plan],
  ['publish', json({}, 'process.exitCode = 9;'), plan],
  ['publish', '', { ...plan, variables: 'wrong' }],
  ['publish', '', { ...plan, connection: 'wrong' }],
  ['publish', '', { ...plan, auth: 'wrong' }],
  ['report', json(changes(2)), { ...plan, 'fail-on-changes': 'true' }],
  ['report', json(changes(0)), { ...plan, comment: 'true' }],
  ['script', json({ steps: 1, script: 'BEGIN;' }), { ...plan, 'output-file': 'deploy.sql' }],
  ['setup-pgdt', '', { version: 'wrong' }],
] as [string, string, Record<string, string>][])('every word can be translated: %s, %s', async (action, program, inputs) => {
  const job = new Job().program('pgdt', program);
  job.marksWords = true;
  writeFileSync(join(job.folder, 'event.json'), '{}');
  job.environment.GITHUB_EVENT_PATH = join(job.folder, 'event.json');

  const { log, summary } = await job.run(action, inputs);

  expect(log).toContain('[');
  // Without the orders for GitHub.
  const others = `${shown(log)}\n${summary}`.replaceAll(/\[[^\]]*\]/g, '').replaceAll(/^::stop-commands::.*$|^::[\w-]+::/gm, '').split('\n').filter(line => /\p{L}/u.test(line));
  expect(others).toEqual([]);
});
