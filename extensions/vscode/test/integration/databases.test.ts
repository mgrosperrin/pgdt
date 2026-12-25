import assert from 'node:assert/strict';
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import * as vscode from 'vscode';
import type { activate } from '../../src/extension.ts';
import { answer, file, find, read, shown, write } from './help.ts';

const extension = vscode.extensions.getExtension<Awaited<ReturnType<typeof activate>>>('publisher-to-choose.pgdt')!;
const password = process.env.PGDT_POSTGRES!;

// Each test continues the one before: the database gets its structure from the project, then the project from the database.
suite('Databases', () => {
  const { showInputBox, showQuickPick, showOpenDialog, showSaveDialog, showWarningMessage, showInformationMessage, showErrorMessage } = vscode.window;
  const project = () => ({ type: 'project', uri: file('Store/Store.pgproj') }) as const;
  const database = () => ({ type: 'connection', connection: extension.exports.connections.named('Store')! }) as const;
  const compare = async (panel = extension.exports.databases.showCompare({ source: project(), target: database() })) => {
    await panel.receive({ type: 'compare' });
    assert.equal(panel.state.error, undefined);
    return panel;
  };

  suiteSetup(async () => {
    await extension.activate();
    await write('Store/Store.pgproj', (await read('Shop/Shop.pgproj')).replace(/ *<ItemGroup>[\s\S]*?<\/ItemGroup>\n?/g, ''));
    await write('Store/store.sql', 'CREATE SCHEMA store;\nCREATE TABLE store.items (\n    id bigint NOT NULL,\n    label text\n);\n');
    await find(() => [...extension.exports.documents.projects.values()].some(uri => uri.path.endsWith('/Store.pgproj')));
  });
  setup(() => void (shown.length = 0));
  teardown(() => void Object.assign(vscode.window, { showInputBox, showQuickPick, showOpenDialog, showSaveDialog, showWarningMessage, showInformationMessage, showErrorMessage }));

  test('a connection is saved without its password', async () => {
    answer('127.0.0.1', '55433', 'store', 'postgres', 'Prefer', 'A password', 'Store', password, 'Keep it in the safe of this computer');

    await vscode.commands.executeCommand('pgdt.addConnection');

    assert.equal(database().connection.host, '127.0.0.1');
    assert.equal(await extension.exports.connections.password(database().connection.id), password);
  });

  test('compares, shows both sides and writes a script', async () => {
    const panel = await compare();
    assert.deepEqual(panel.differences.map(({ kind, element }) => `${kind} ${element}`), ['create schema:store', 'create table:store.items']);

    await panel.receive({ type: 'open', id: panel.differences[1]!.id });
    await find(() => vscode.window.tabGroups.activeTabGroup.activeTab?.input instanceof vscode.TabInputTextDiff);
    const { original, modified } = vscode.window.tabGroups.activeTabGroup.activeTab!.input as vscode.TabInputTextDiff;
    assert.equal((await vscode.workspace.openTextDocument(original)).getText(), '');
    assert.match((await vscode.workspace.openTextDocument(modified)).getText(), /^CREATE TABLE store\.items/);

    answer();
    await panel.receive({ type: 'select', ids: [panel.differences[1]!.id], isSelected: false });
    await panel.receive({ type: 'script' });
    const { document } = vscode.window.activeTextEditor!;
    assert.ok(document.isUntitled);
    assert.match(document.getText(), /CREATE SCHEMA "store"/);
    assert.doesNotMatch(document.getText(), /CREATE TABLE/);
  });

  test('tries, then publishes with a profile that names the connection', async () => {
    await write('Store/test.publish.json', '{ "connection": "Store" }\n');
    answer('Store/test.publish.json', 'Try, Then Cancel');
    await vscode.commands.executeCommand('pgdt.publish', file('Store/Store.pgproj'));
    assert.match(shown.join('\n'), /Steps: 2\. To create: 2\.[\s\S]*Everything was cancelled/);

    // Someone changes the project before the answer: nothing happens without another question.
    const script = await read('Store/store.sql');
    answer('Store/test.publish.json', async () => {
      await write('Store/store.sql', `${script}CREATE TABLE store.others (id int);\n`);
      return 'Publish';
    }, async () => {
      await write('Store/store.sql', script);
      return 'Publish';
    }, 'Publish');
    await vscode.commands.executeCommand('pgdt.publish', file('Store/Store.pgproj'));
    assert.equal(shown.filter(message => /has changed since/.test(message)).length, 2);
    assert.match(shown.at(-1)!, /now has this structure/);
    assert.deepEqual((await compare()).differences, []);
  });

  test('says what destroys data before doing it', async () => {
    await write('Store/store.sql', (await read('Store/store.sql')).replace(',\n    label text', ''));
    const panel = await compare();
    assert.deepEqual(panel.items.flatMap(({ risks }) => risks.map(({ kind }) => kind)), ['dataLoss']);

    // Someone changes the project before the answer: what the user chose is not there any more.
    const script = await read('Store/store.sql');
    answer(async () => {
      await write('Store/store.sql', script.replace('store.items (', 'store.items (\n    code text,'));
      return 'Publish and Destroy Data';
    });
    await panel.receive({ type: 'publish' });
    assert.match(shown.at(-1)!, /could not do its work/);
    await write('Store/store.sql', script);

    answer('Publish and Destroy Data');
    const publishing = panel.receive({ type: 'publish' });
    // A second click does nothing.
    await panel.receive({ type: 'publish' });
    await publishing;

    assert.match(shown.join('\n'), /This destroys data:\n• .*label/);
    assert.deepEqual(panel.differences, []);
  });

  test('updates a project from the database', async () => {
    await write('Store/store.sql', (await read('Store/store.sql')).replace('id bigint', 'id integer'));
    const panel = await compare(extension.exports.databases.showCompare({ source: database(), target: project() }));

    answer('Change the Files');
    await panel.receive({ type: 'updateProject' });

    assert.match(await read('Store/store.sql'), /id bigint/);
    assert.deepEqual(panel.differences, []);
  });

  test('saves a comparison and opens it again', async () => {
    const saved = file('Store/store.pgcompare.json');
    answer(saved);
    const panel = extension.exports.databases.showCompare({ source: project(), target: database() });
    await panel.receive({ type: 'option', name: 'ignoreOwner', value: true });
    await panel.receive({ type: 'save' });
    assert.match(await read('Store/store.pgcompare.json'), /"path": "Store\.pgproj"[\s\S]*"name": "Store"/);

    const other = extension.exports.databases.showCompare();
    assert.ok(await other.load(saved));
    assert.deepEqual([other.state.source, other.state.target, other.state.options], [panel.state.source, 'Store', { ignoreOwner: true }]);
  });

  test('imports the database', async () => {
    answer('Store', 'Imported', 'A folder for each schema', file('.'));

    await vscode.commands.executeCommand('pgdt.import');

    assert.match(await read('Imported/store/items.sql'), /CREATE TABLE store\.items/);
    assert.match(shown.at(-1)!, /The project Imported/);
  });

  test('says why it cannot connect, and can be stopped', async () => {
    const connection = { ...database().connection, id: 'wrong', name: 'Wrong' };
    await extension.exports.connections.save(connection);
    await extension.exports.connections.setPassword('wrong', 'not this one', false);
    const panel = extension.exports.databases.showCompare({ source: project(), target: { type: 'connection', connection } });
    await panel.receive({ type: 'compare' });
    assert.match(panel.state.error!, /could not do its work[\s\S]*password/);

    const running = panel.receive({ type: 'compare' });
    await panel.receive({ type: 'cancel' });
    await running;
    assert.deepEqual([panel.state.error, panel.state.busy], [undefined, undefined]);
  });

  test('forgets a result when its connection changes', async () => {
    await write('Store/store.sql', 'CREATE SCHEMA other;\n');
    const old = extension.exports.connections.named('Wrong')!;
    await extension.exports.connections.save({ ...old, name: 'Right' });
    await extension.exports.connections.setPassword(old.id, password, false);
    const panel = await compare(extension.exports.databases.showCompare({ source: project(), target: { type: 'connection', connection: extension.exports.connections.named('Right')! } }));
    assert.notEqual(panel.differences.length, 0);

    await extension.exports.connections.save({ ...old, name: 'Right', host: 'localhost' });
    assert.deepEqual([panel.differences.length, panel.state.target], [0, 'Right']);
    await extension.exports.connections.delete(old.id);
    assert.equal(panel.state.target, undefined);
  });

  test('no password is in a file or in the output', () => {
    const files = (folder: string): string[] => readdirSync(folder, { withFileTypes: true, recursive: true }).filter(entry => entry.isFile()).map(entry => join(entry.parentPath, entry.name));
    const all = [...files(join(process.env.PGDT_TEST_FOLDER!, 'workspace')), ...files(join(process.env.PGDT_TEST_FOLDER!, 'user'))];

    assert.ok(all.some(path => /PGDT.*\.log$/.test(path) && readFileSync(path, 'utf8').includes('pgdt compare')), 'the output is there');
    assert.deepEqual(all.filter(path => /not this one/.test(readFileSync(path, 'latin1')) || readFileSync(path, 'latin1').includes(password)), []);
  });
});
