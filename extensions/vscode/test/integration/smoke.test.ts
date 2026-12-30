import assert from 'node:assert/strict';
import * as vscode from 'vscode';
import { file, find, hoverOf, write } from './help.ts';

// What works in the same way for the extension of the sources and for an installed .vsix.
suite('With a project', () => {
  test('shows the problems of a script', async () => {
    await write('Shop/wrong.sql', 'CREATE VIEW app.wrong AS SELECT id, nothing FROM app.orders;\n');

    const [problem] = await find(() => vscode.languages.getDiagnostics(file('Shop/wrong.sql')));
    assert.equal(problem!.source, 'pgdt');
    assert.match(JSON.stringify(problem!.code), /PGDT\d{4}/);

    await vscode.workspace.fs.delete(file('Shop/wrong.sql'));
    await find(() => vscode.languages.getDiagnostics(file('Shop/wrong.sql')).length === 0);
  });

  test('knows the scripts of the project, and leaves the others alone', async () => {
    const script = await vscode.workspace.openTextDocument(file('Shop/orders.sql'));
    await find(() => script.languageId === 'pgdt-sql');
    const other = await vscode.workspace.openTextDocument(file('other/queries.sql'));

    assert.equal(await find(() => hoverOf(other, 'orders')), 'other extension');
    const hover = await find(() => hoverOf(script, 'orders'));
    assert.match(hover, /orders/);
    assert.doesNotMatch(hover, /other extension/);
    assert.equal(other.languageId, 'sql');
    assert.deepEqual(vscode.languages.getDiagnostics(other.uri), []);
  });

  test('leaves the language that the user chooses', async () => {
    const script = await vscode.workspace.openTextDocument(file('Shop/app.sql'));
    await find(() => script.languageId === 'pgdt-sql');

    await vscode.languages.setTextDocumentLanguage(script, 'sql');
    await new Promise(done => setTimeout(done, 300));

    assert.equal(script.languageId, 'sql');
    await vscode.languages.setTextDocumentLanguage(script, 'pgdt-sql');
  });

  test('builds, and shows what stops the build', async () => {
    const tasks = await vscode.tasks.fetchTasks({ type: 'pgdt' });
    assert.deepEqual(tasks.map(({ definition }) => `${definition.target} ${definition.project}`), ['build Shop/Shop.pgproj', 'rebuild Shop/Shop.pgproj', 'clean Shop/Shop.pgproj']);
    const run = async (index: number) => {
      const ended = new Promise<number | undefined>(done => {
        const listener = vscode.tasks.onDidEndTaskProcess(({ execution, exitCode }) => {
          if (execution.task.definition.type === 'pgdt') {
            listener.dispose();
            done(exitCode);
          }
        });
      });
      await vscode.tasks.executeTask(tasks[index]!);
      return await ended;
    };

    assert.equal(await run(0), 0);
    await vscode.workspace.fs.stat(file('Shop/bin/Debug/Shop.pgpac'));
    await write('Shop/wrong.sql', 'CREATE VIEW app.wrong AS SELECT nothing FROM app.orders;\n');
    assert.equal(await run(0), 1);
    await vscode.workspace.fs.delete(file('Shop/wrong.sql'));
  });
});
