// The tests in a real VS Code, with the real language server. Before them: eng/build.sh local-feed && eng/build.sh dist <runtime identifier>
//   PGDT_VSCODE     a VS Code that is there, instead of a download
//   PGDT_POSTGRES   the password of the user postgres in an empty database store of 127.0.0.1:55433, to test what needs a server
//   PGDT_EXTENSIONS a folder of installed extensions, to test an installed .vsix and not the sources
import { mkdirSync, mkdtempSync, realpathSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { defineConfig } from '@vscode/test-cli';
import { build } from 'esbuild';

const installed = process.env.PGDT_EXTENSIONS;
const files = installed ? ['smoke'] : ['smoke', 'commands', ...(process.env.PGDT_POSTGRES ? ['databases'] : [])];
if (!installed && !process.env.PGDT_POSTGRES) {
  console.warn('Without PGDT_POSTGRES, no test uses a database.');
}

await build({ entryPoints: files.map(name => `test/integration/${name}.test.ts`), outdir: 'dist/test', outExtension: { '.js': '.cjs' }, bundle: true, platform: 'node', format: 'cjs', external: ['vscode', 'mocha'] });

// A folder with a project, and with a script of someone else.
// The machines of GitHub have the short name of a folder in TEMP, such as RUNNER~1. The language server answers with the long one.
const folder = mkdtempSync(join(realpathSync.native(tmpdir()), 'pgdt vscode é '));
const { sdkVersion } = JSON.parse((await import('node:fs')).readFileSync('dist/templates.json', 'utf8'));
const write = (path, text) => {
  mkdirSync(join(folder, 'workspace', path, '..'), { recursive: true });
  writeFileSync(join(folder, 'workspace', path), text);
};
write('nuget.config', `<configuration><packageSources><clear /><add key="local" value="${resolve('../../artifacts/local-feed')}" /></packageSources></configuration>`);
write('Shop/Shop.pgproj', `<Project Sdk="PGDT.Sdk/${sdkVersion}">\n  <PropertyGroup>\n    <PostgresVersion>17</PostgresVersion>\n  </PropertyGroup>\n</Project>\n`);
write('Shop/app.sql', 'CREATE SCHEMA app;\n');
write('Shop/orders.sql', 'CREATE TABLE app.orders (\n    id bigint NOT NULL,\n    CONSTRAINT orders_pkey PRIMARY KEY (id)\n);\n');
write('other/queries.sql', 'SELECT * FROM orders;\n');

export default defineConfig({
  // In this order: the tests with a database add a project.
  files: files.map(name => `dist/test/${name}.test.cjs`),
  extensionDevelopmentPath: [...(installed ? [] : [resolve('.')]), resolve('test/integration/other-extension')],
  workspaceFolder: join(folder, 'workspace'),
  launchArgs: ['--user-data-dir', join(folder, 'user'), '--disable-workspace-trust', ...(installed ? ['--extensions-dir', resolve(installed)] : ['--extensions-dir', join(folder, 'extensions')])],
  env: { NUGET_PACKAGES: join(folder, 'packages'), PGDT_TEST_FOLDER: folder },
  ...(process.env.PGDT_VSCODE ? { useInstallation: { fromPath: process.env.PGDT_VSCODE } } : { version: 'stable' }),
  mocha: { ui: 'tdd', timeout: 90_000 },
});
