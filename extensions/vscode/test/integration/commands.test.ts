import assert from 'node:assert/strict';
import * as vscode from 'vscode';
import type { activate } from '../../src/extension.ts';
import type { Node } from '../../src/explorer.ts';
import { file, find, read, write } from './help.ts';

const extension = vscode.extensions.getExtension<Awaited<ReturnType<typeof activate>>>('publisher-to-choose.pgdt')!;

/** Answers the questions of a command, in their order: a text, or what to look for in a list. */
function answer(...answers: (string | vscode.Uri)[]): void {
  const next = () => answers.shift() ?? assert.fail('one question too many');
  Object.assign(vscode.window, {
    showInputBox: async (options: vscode.InputBoxOptions) => {
      const text = next() as string;
      assert.equal(await options.validateInput?.(text), undefined);
      return text;
    },
    showQuickPick: async (items: (string | vscode.QuickPickItem)[]) => {
      const text = next() as string;
      return items.find(item => (typeof item === 'string' ? item : item.label) === text) ?? assert.fail(`no ${text} in ${JSON.stringify(items)}`);
    },
    showOpenDialog: async () => [next()],
  });
}

suite('Commands', () => {
  const { showInputBox, showQuickPick, showOpenDialog } = vscode.window;
  suiteSetup(() => extension.activate());
  teardown(() => void Object.assign(vscode.window, { showInputBox, showQuickPick, showOpenDialog }));

  test('the explorer shows what the project has', async () => {
    const { explorer, documents } = extension.exports;
    const project: Node = { type: 'project', project: documents.projects.values().next().value! };
    const open = async (...labels: string[]) => {
      let node: Node = project;
      for (const label of labels) {
        node = (await explorer.getChildren(node)).find(child => explorer.getTreeItem(child).label === label) ?? assert.fail(`no ${label}`);
      }

      return node;
    };

    await find(async () => (await explorer.getChildren(project)).length > 1);
    const kind = (await explorer.getChildren(await open('app'))).find(node => node.type === 'kind' && node.kind.kind.id === 'table')!;
    const table = (await explorer.getChildren(kind))[0]!;
    assert.equal(explorer.getTreeItem(table).label, 'orders');
    assert.ok((await explorer.getChildren(table)).length > 0);

    await vscode.commands.executeCommand('pgdt.copyScript', table);
    assert.match(await vscode.env.clipboard.readText(), /^CREATE TABLE "app"\."orders"/);
    await vscode.commands.executeCommand('pgdt.goToDefinition', table);
    assert.equal(vscode.window.activeTextEditor?.document.uri.toString(), file('Shop/orders.sql').toString());
  });

  test('Add Item creates a script that compiles', async () => {
    await vscode.window.showTextDocument(file('Shop/orders.sql'));
    answer('PostgreSQL Table', 'Order lines', 'app');

    await vscode.commands.executeCommand('pgdt.addItem');

    assert.match(await read('Shop/Order lines.sql'), /^CREATE TABLE app\."Order lines" \(/);
    assert.equal(vscode.window.activeTextEditor?.document.uri.toString(), file('Shop/Order lines.sql').toString());
    await find(async () => /Order lines/.test(JSON.stringify(await extension.exports.server.model(file('Shop/Shop.pgproj').toString()))));
    assert.deepEqual(vscode.languages.getDiagnostics(file('Shop/Order lines.sql')), []);
  });

  test('the explorer follows the scripts of the disk', async () => {
    await write('Shop/orders.sql', `${await read('Shop/orders.sql')}CREATE TABLE app.later (id int);\n`);

    await find(async () => {
      const [project] = await extension.exports.explorer.getChildren();
      return /"name":"later"/.test(JSON.stringify(await extension.exports.explorer.getChildren(project)));
    });
  });

  test('New Project creates one next to the others, and Add Reference uses it', async () => {
    answer('Shell', '17', file('.'));
    await vscode.commands.executeCommand('pgdt.newProject');
    assert.match(await read('Shell/Shell.pgproj'), /<PostgresVersion>17</);
    await find(() => extension.exports.documents.projects.size === 2);

    await vscode.window.showTextDocument(file('Shop/orders.sql'));
    answer('A project', 'Shell/Shell.pgproj');
    await vscode.commands.executeCommand('pgdt.addReference');
    assert.match(await read('Shop/Shop.pgproj'), /<ProjectReference Include="\.\.\/Shell\/Shell\.pgproj" \/>/);
    await find(async () => (await extension.exports.server.model(file('Shop/Shop.pgproj').toString()))?.references.some(({ name }) => name === 'Shell'));
  });

  test('a rename changes the scripts, and a refactorlog that nobody saved', async () => {
    await write('Shop/Shop.refactorlog.json', '{ "formatVersion": 1, "operations": [] }\n');
    const log = await vscode.workspace.openTextDocument(file('Shop/Shop.refactorlog.json'));
    const typing = new vscode.WorkspaceEdit();
    typing.insert(log.uri, new vscode.Position(0, 0), '\n\n\n');
    await vscode.workspace.applyEdit(typing);
    const document = await vscode.workspace.openTextDocument(file('Shop/orders.sql'));
    await find(() => document.languageId === 'pgdt-sql');
    // The server refuses until it has read the project again, with its new file.
    const edit = await find(() => vscode.commands.executeCommand<vscode.WorkspaceEdit>('vscode.executeDocumentRenameProvider', document.uri, document.positionAt(document.getText().indexOf('orders')), 'sales')
      .then(result => result, () => undefined));

    assert.ok(await vscode.workspace.applyEdit(edit));
    assert.match(document.getText(), /app\.sales/);
    assert.match(JSON.stringify(JSON.parse(log.getText())), /app\.sales/);
    await vscode.workspace.saveAll();
  });

  test('the server starts again, once', async () => {
    await Promise.all([vscode.commands.executeCommand('pgdt.restartServer'), vscode.commands.executeCommand('pgdt.restartServer')]);
    await write('Shop/wrong.sql', 'CREATE TABLE app.x (id nothing);\n');
    await find(() => vscode.languages.getDiagnostics(file('Shop/wrong.sql')));
    await new Promise(done => setTimeout(done, 500));
    assert.equal(vscode.languages.getDiagnostics(file('Shop/wrong.sql')).length, 1);
  });
});
