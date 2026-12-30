import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { describe, expect, onTestFinished, test } from 'vitest';
import { NoProgram, parseJsonc, runPgdt, toArguments } from '../../src/cli.ts';
import { readSession, writeSession } from '../../src/compare/session.ts';
import { type Difference, firstSelection, partsOf, rowsOf, toItem, visible } from '../../src/compare/view.ts';
import { type Connection, Connections, toConnectionString } from '../../src/connections.ts';

const difference = (id: string, kind: Difference['kind'], element: string, more: Partial<Difference> = {}): Difference =>
  ({ id, kind, element, messageId: '', message: `${element} ${kind}`, properties: [], risks: [], children: [], ...more });

describe('the list of a comparison', () => {
  const items = [
    difference('1', 'create', 'table:app.orders'),
    difference('2', 'drop', 'table:app.old', { children: [difference('', 'drop', 'column:app.old.id', { risks: [{ kind: 'dataLoss', messageId: '', message: 'Lost' }] })] }),
    difference('3', 'alter', 'function:app.total(bigint, "a.b".c)'),
    difference('4', 'create', 'schema:app'),
    difference('5', 'alter', 'table:"My.schema"."Order lines"'),
  ].map(one => toItem(one));
  const all = { text: '', actions: ['create', 'alter', 'rename', 'drop'] as Difference['kind'][], onlyRisks: false };
  const show = (filter: Partial<typeof all> = {}, closed: string[] = []) => rowsOf(items, { ...all, ...filter }, new Set(closed)).map(row => row.type === 'group' ? `${row.kind} ${row.schema}: ${row.ids}` : `  ${row.item.name}`);

  test('has a group for each kind and schema', () => {
    expect(show()).toEqual(['function app: 3', '  total(bigint, "a.b".c)', 'schema : 4', '  app', 'table My.schema: 5', '  "Order lines"', 'table app: 1,2', '  orders', '  old']);
  });

  test('can be closed, searched and filtered', () => {
    expect(show({}, ['table app'])).toContain('table app: 1,2');
    expect(show({}, ['table app'])).not.toContain('  orders');
    expect(show({ text: 'ORDER table' })).toEqual(['table My.schema: 5', '  "Order lines"', 'table app: 1', '  orders']);
    expect(show({ actions: ['drop'] })).toEqual(['table app: 2', '  old']);
    expect(show({ onlyRisks: true })).toEqual(['table app: 2', '  old']);
  });

  test('says what the deployment does to a part of an object', () => {
    const risk = { kind: 'dataLoss', text: 'The values are lost' };
    const table = difference('1', 'alter', 'table:app.t', { children: [difference('', 'drop', 'column:app.t.c')] });
    expect(toItem(table, new Map([['column:app.t.c', [risk]], ['column:app.u.c', [risk]]])).risks).toEqual([risk]);
  });

  test('starts without what destroys something', () => {
    expect(firstSelection(items)).toEqual(['1', '3', '4', '5']);
  });

  test('stays fast with ten thousand lines, and shows few of them', () => {
    const many = Array.from({ length: 10_000 }, (_, index) => toItem(difference(String(index), 'alter', `table:s${index % 50}.t${index}`)));
    const start = performance.now();
    expect(rowsOf(many, all, new Set())).toHaveLength(10_050);
    expect(performance.now() - start).toBeLessThan(500);
    expect(visible(10_050, 26, 26_000, 520)).toEqual({ start: 980, end: 1041 });
    expect(visible(3, 26, 0, 520)).toEqual({ start: 0, end: 3 });
  });
});

test('a profile can have comments', () => {
  expect(parseJsonc('{ // the "database"\n "connection": "a//b, }", /* , */ }')).toEqual({ connection: 'a//b, }' });
});

test.each([['app.orders', ['app', 'orders']], ['"a.b"."c""d"', ['a.b', 'c"d']], ['app.f(a.b)', ['app', 'f(a.b)']]])('the parts of %s', (name, parts) => {
  expect(partsOf(name)).toEqual(parts);
});

describe('a saved comparison', () => {
  const session = { source: { type: 'project' as const, path: '../Shop.pgproj' }, target: { type: 'connection' as const, name: 'Test' }, options: { ignoreOwner: true }, excluded: ['0123456789abcdef'] };

  test('comes back', () => {
    expect(readSession(writeSession(session), ['ignoreOwner'])).toEqual(session);
  });

  test('gives nothing that it should not', () => {
    expect(readSession('{', [])).toBeUndefined();
    expect(readSession('[]', [])).toBeUndefined();
    expect(readSession('{ "schemaVersion": 1, "source": { "type": "connection", "path": "a" }, "options": { "target": "Host=evil", "ignoreOwner": {} }, "excluded": ["--yes"] }', ['ignoreOwner']))
      .toEqual({ source: undefined, target: undefined, options: {}, excluded: [] });
  });
});

describe('connections', () => {
  const connection: Connection = { id: 'a', name: 'Test', host: 'db', port: 5432, database: 'x";Host="evil', user: 'me', sslMode: 'Require', auth: 'password' };
  const create = () => {
    const [settings, secrets] = [new Map<string, unknown>(), new Map<string, string>()];
    return {
      settings, secrets,
      connections: new Connections({ get: <T>(key: string) => settings.get(key) as T, update: async (key, value) => void settings.set(key, value) },
        { get: async key => secrets.get(key), store: async (key, value) => void secrets.set(key, value), delete: async key => void secrets.delete(key) }),
    };
  };

  test('quote their values', () => {
    expect(toConnectionString(connection)).toBe('Host="db";Port="5432";Database="x"";Host=""evil";Username="me";SSL Mode="Require"');
  });

  test('keep a password in the safe only', async () => {
    const { connections, settings, secrets } = create();
    await connections.save(connection);
    await connections.setPassword('a', 's3cret', true);

    expect(JSON.stringify([...settings])).not.toContain('s3cret');
    expect([...secrets.values()]).toEqual(['s3cret']);
    await connections.delete('a');
    expect([connections.all, secrets.size]).toEqual([[], 0]);
  });

  test('never give a password to another server', async () => {
    const { connections } = create();
    await connections.save(connection);
    await connections.setPassword('a', 's3cret', true);
    await connections.save({ ...connection, name: 'Other name' });
    expect(await connections.password('a')).toBe('s3cret');

    await connections.save({ ...connection, host: 'evil' });
    expect(await connections.password('a')).toBeUndefined();
  });
});

describe('pgdt', () => {
  const create = (script: string) => {
    const folder = mkdtempSync(join(tmpdir(), 'pgdt cli '));
    onTestFinished(() => rmSync(folder, { recursive: true, force: true }));
    writeFileSync(join(folder, 'pgdt.cjs'), script);
    return (args: string[], options = {}) => runPgdt<{ args: string[]; input: string }>(process.execPath, [join(folder, 'pgdt.cjs'), ...args], { cwd: folder, ...options });
  };

  test('gets passwords by its input, and never as arguments', async () => {
    const lines: string[] = [];
    const run = create(`let input = ''; process.stdin.on('data', data => { input += data; if (input.split('\\n').length < 3) return; process.stdin.destroy();
      process.stderr.write('Reading é\\nDone'); console.log(JSON.stringify({ args: process.argv.slice(2), input })); process.exitCode = 3; });`);

    const { code, result } = await run(['compare'], { passwords: ['one', ''], onLine: (line: string) => lines.push(line) });

    expect(code).toBe(3);
    expect(result).toMatchObject({ args: ['compare', '--output', 'json', '--password-stdin'], input: 'one\n\n' });
    expect(lines).toEqual(['Reading é', 'Done']);
  });

  test('can be stopped', async () => {
    const controller = new AbortController();
    const running = create("process.stdin.on('end', () => process.exit(4)).resume(); console.error('ready');")([], { signal: controller.signal, onLine: () => controller.abort() });

    expect(await running).toEqual({ code: 4, result: undefined });
  });

  test('may be missing', async () => {
    await expect(runPgdt('/nowhere/pgdt', [], { cwd: tmpdir() })).rejects.toThrow(NoProgram);
  });

  test('gets the options that have a value', () => {
    expect(toArguments({ ignoreOwner: true, lockTimeout: '5', includeSchemas: '', profile: undefined })).toEqual(['--ignore-owner=true', '--lock-timeout=5']);
  });
});
