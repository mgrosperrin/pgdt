// Writes dist/: the program, the templates of src/PGDT.Templates and the licenses of the packages.
import { copyFileSync, mkdirSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';
import { build } from 'esbuild';

const root = dirname(dirname(fileURLToPath(import.meta.url)));
const repository = join(root, '../..');
process.chdir(root);
rmSync('dist', { recursive: true, force: true });
mkdirSync('dist');

const { metafile } = await build({
  entryPoints: ['src/extension.ts'], outfile: 'dist/extension.cjs', bundle: true, platform: 'node', format: 'cjs', target: 'node22',
  external: ['vscode'], minify: true, legalComments: 'none', metafile: true,
});
await build({ entryPoints: ['webview/compare.ts'], outfile: 'dist/compare.js', bundle: true, format: 'iife', target: 'chrome138', minify: true, legalComments: 'none' });
for (const name of ['publish-profile', 'refactorlog']) {
  copyFileSync(join(repository, `docs/schemas/${name}.schema.json`), `dist/${name}.schema.json`);
}

const packages = [...new Set(Object.keys(metafile.inputs).map(path => /^node_modules\/((?:@[^/]+\/)?[^/]+)/.exec(path)?.[1]).filter(name => name))].sort();
writeFileSync('THIRD-PARTY-NOTICES.txt', packages.map(name => {
  const folder = join('node_modules', name);
  const { version, license } = JSON.parse(readFileSync(join(folder, 'package.json'), 'utf8'));
  const file = readdirSync(folder).find(entry => /^licen[cs]e/i.test(entry));
  if (file === undefined) {
    throw new Error(`${name} has no license file`);
  }

  return `${name} ${version} (${license})\n\n${readFileSync(join(folder, file), 'utf8').trim()}\n`;
}).join(`\n${'-'.repeat(80)}\n\n`));

const catalog = join(repository, 'src/PGDT.Templates/templates');
const read = path => readFileSync(path, 'utf8').replaceAll('\r\n', '\n');
const templates = readdirSync(catalog).sort().map(id => {
  const folder = join(catalog, id);
  const { $schema, ...template } = JSON.parse(read(join(folder, 'template.json')));
  const names = readdirSync(folder);
  const files = names.includes('content')
    ? readdirSync(join(folder, 'content'), { recursive: true, withFileTypes: true }).filter(entry => entry.isFile()).map(entry => join(entry.parentPath, entry.name)).map(path => [relative(join(folder, 'content'), path).replaceAll('\\', '/'), read(path)])
    : [['{{name}}.sql', read(join(folder, 'content.sql'))]];
  const translations = names.map(name => /^template\.(.+)\.json$/.exec(name)).filter(match => match).map(([name, culture]) => [culture.toLowerCase(), JSON.parse(read(join(folder, name)))]);
  return { id, ...template, files: Object.fromEntries(files), translations: Object.fromEntries(translations) };
});
const props = read(join(repository, 'Directory.Build.props'));
const reserved = JSON.parse(read('eng/reserved-words.json'));
writeFileSync('dist/templates.json', JSON.stringify({ sdkVersion: /<Version>(.*)<\/Version>/.exec(props)[1], reserved, templates }));
