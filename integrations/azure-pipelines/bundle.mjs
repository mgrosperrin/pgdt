// Writes dist/, the content of the extension: each task with its own program, task.json and strings.
// Nothing here is committed. The words come from tasks/*.json and from the messages.json of the sources.
import { cpSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { build } from 'esbuild';

const read = path => JSON.parse(readFileSync(path, 'utf8'));
const write = (path, value) => writeFileSync(path, `${JSON.stringify(value, null, 2)}\n`);
const camel = name => name.replaceAll(/[-.](\w)/g, (_, letter) => letter.toUpperCase());
const { version } = read('package.json');

// Azure only knows numbers, and an agent keeps a task until they change: PGDT_TRY gives another patch for each try in a private organization.
const [major, minor, patch] = version.split(/[.-]/);
const taskVersion = { Major: Number(major), Minor: Number(minor), Patch: Number(process.env.PGDT_TRY ?? patch) };
const messages = Object.fromEntries(Object.entries({ ...read('../shared/messages.json'), ...read('src/messages.json') })
  .map(([key, { text }]) => [camel(key), text.replaceAll('%', '%%').replaceAll(/\{\w+\}/g, '%s')]));

const names = readdirSync('tasks').map(file => file.replace('.json', '')).sort();
for (const name of names) {
  const folder = `dist/${name}`;
  mkdirSync(`${folder}/Strings/resources.resjson/en-US`, { recursive: true });
  const { metafile } = await build({
    stdin: { contents: `import { run } from './src/main.ts'; run('${name}', __dirname);`, resolveDir: '.' },
    outfile: `${folder}/index.js`,
    bundle: true,
    minify: true,
    platform: 'node',
    target: 'node20',
    format: 'cjs',
    charset: 'utf8',
    legalComments: 'none',
    metafile: true,
    logOverride: { 'empty-import-meta': 'silent' },
  });
  write(`${folder}/package.json`, { private: true, type: 'commonjs' });

  const definition = read(`tasks/${name}.json`);
  const { id, friendlyName, description, instanceNameFormat, ...rest } = definition;
  const task = {
    $schema: 'https://raw.githubusercontent.com/Microsoft/azure-pipelines-task-lib/master/tasks.schema.json',
    id, name, friendlyName, description,
    helpUrl: 'https://github.com/mgrosperrin/pgdt/blob/main/docs/user/guides/ci-azure-pipelines.md',
    helpMarkDown: '[Guide](https://github.com/mgrosperrin/pgdt/blob/main/docs/user/guides/ci-azure-pipelines.md)',
    category: name === 'PgdtBuild' ? 'Build' : name === 'PgdtInstall' ? 'Tool' : 'Deploy',
    author: 'PostgreSQL Data Tools',
    version: taskVersion,
    minimumAgentVersion: '4.248.0',
    instanceNameFormat,
    ...rest,
    execution: { Node24: { target: 'index.js' }, Node20_1: { target: 'index.js' } },
    messages,
  };
  write(`${folder}/task.json`, task);
  write(`${folder}/Strings/resources.resjson/en-US/resources.resjson`, {
    'loc.friendlyName': friendlyName,
    'loc.helpMarkDown': task.helpMarkDown,
    'loc.description': description,
    'loc.instanceNameFormat': instanceNameFormat,
    ...Object.fromEntries(task.inputs.flatMap(input => [[`loc.input.label.${input.name}`, input.label], [`loc.input.help.${input.name}`, input.helpMarkDown]])),
    ...Object.fromEntries(Object.entries(messages).map(([key, text]) => [`loc.messages.${key}`, text])),
  });

  // The program has a copy of these libraries, so their licenses go with it.
  const libraries = new Set(Object.keys(metafile.inputs).map(path => /^(.*node_modules\/(?:@[^/]+\/)?[^/]+)\//.exec(path)?.[1]).filter(Boolean));
  writeFileSync(`${folder}/licenses.txt`, [...libraries].map(library => {
    const about = read(`${library}/package.json`);
    const file = readdirSync(library).find(entry => /^licen[cs]e/i.test(entry));
    return `${about.name} ${about.version} (${about.license})\n\n${file ? readFileSync(`${library}/${file}`, 'utf8').replaceAll('\r', '').trim() : 'No license file.'}\n`;
  }).sort().join(`\n${'-'.repeat(80)}\n\n`));
  cpSync('icon.png', `${folder}/icon.png`);
}

const extension = read('vss-extension.json');
extension.version = Object.values(taskVersion).join('.');
extension.files = names.map(path => ({ path }));
extension.contributions.push(...names.map(name => ({ id: name, type: 'ms.vss-distributed-task.task', targets: ['ms.vss-distributed-task.tasks'], properties: { name } })));
write('dist/vss-extension.json', extension);
cpSync('icon.png', 'dist/icon.png');
cpSync('overview.md', 'dist/overview.md');
cpSync('../../LICENSE', 'dist/LICENSE');
