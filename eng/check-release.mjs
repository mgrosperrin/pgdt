// Usage: node eng/check-release.mjs <version> <number of runtimes>
// Looks in what a release would publish: a missing or a forgotten file is easier to see here than after the publication.
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { readdirSync, readFileSync } from 'node:fs';
import { basename, dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const release = join(dirname(dirname(fileURLToPath(import.meta.url))), 'artifacts', 'release');
const [, , version, count] = process.argv;
const problems = [];
const check = (isRight, problem) => isRight || problems.push(problem);
const run = (program, ...args) => execFileSync(program, args, { encoding: 'utf8', maxBuffer: 1 << 28 });
const files = folder => readdirSync(join(release, folder)).map(name => join(release, folder, name));
const listZip = file => run('unzip', '-Z1', file).trim().split('\n');
const readZip = (file, entry) => run('unzip', '-p', file, entry);

/** What nobody must find in a release: sources, settings and secrets of a developer. */
const forbidden = /(^|\/)(\.env.*|.*\.(pem|pfx|key|user|snk)|\.git|node_modules|test|src)(\/|$)/i;
const checkFiles = (file, entries, ...needed) => {
  entries.filter(entry => forbidden.test(entry)).forEach(entry => check(false, `${file} has ${entry}`));
  needed.forEach(one => check(entries.some(entry => entry === one || (one instanceof RegExp && one.test(entry))), `${file} does not have ${one}`));
};

const packages = files('nuget');
check(packages.length === 3, `There are ${packages.length} NuGet packages`);
for (const file of packages) {
  // The templates only have what we wrote.
  checkFiles(file, listZip(file), /\.nuspec$/, 'README.md', ...(file.includes('PGDT.Templates') ? [] : [/THIRD-PARTY-NOTICES\.md$/]));
  const nuspec = readZip(file, '*.nuspec');
  for (const text of [`<version>${version}</version>`, '<license type="expression">MIT</license>', '<repository type="git"', '<description>', '<readme>']) {
    check(nuspec.includes(text), `${file} does not say ${text}`);
  }
}

const programs = files('programs');
check(programs.length === 2 * count, `There are ${programs.length} archives of programs`);
for (const file of programs) {
  const entries = run('tar', '-tzf', file).trim().split('\n').map(entry => entry.replace(/^\.\//, ''));
  checkFiles(file, entries, 'LICENSE', 'THIRD-PARTY-NOTICES.md', /^pgdt(-language-server)?(\.exe)?$/);
}

const extensions = files('vscode');
check(extensions.length === Number(count), `There are ${extensions.length} extensions of VS Code`);
for (const file of extensions) {
  checkFiles(file, listZip(file), 'extension/dist/extension.cjs', 'extension/dist/compare.js', 'extension/THIRD-PARTY-NOTICES.txt', /^extension\/LICENSE/,
    /^extension\/server\/pgdt(\.exe)?$/, /^extension\/server\/pgdt-language-server(\.exe)?$/);
  check(JSON.parse(readZip(file, 'extension/package.json')).version === version.replace(/-.*/, ''), `${file} has another version`);
}

const [tasks, ...others] = files('azure-pipelines');
check(tasks !== undefined && others.length === 0, 'There is not one extension of Azure DevOps');
checkFiles(tasks, listZip(tasks), 'extension.vsixmanifest', /task\.json$/);

for (const file of files('sbom')) {
  const { bomFormat, components = [] } = JSON.parse(readFileSync(file, 'utf8'));
  check(bomFormat === 'CycloneDX', `${file} is not a CycloneDX file`);
  check(components.length > 0, `${file} is empty`);
}

// The actions and the tasks of Azure Pipelines read it like this: integrations/shared/tool.ts.
const sums = new Map(readFileSync(join(release, 'SHA256SUMS'), 'utf8').trim().split('\n').map(line => line.split(/\s+\*?/).reverse()));
const assets = ['programs', 'vscode', 'azure-pipelines', 'sbom'].flatMap(files);
check(sums.size === assets.length, `SHA256SUMS has ${sums.size} files instead of ${assets.length}`);
for (const file of assets) {
  check(sums.get(basename(file)) === createHash('sha256').update(readFileSync(file)).digest('hex'), `SHA256SUMS is wrong about ${file}`);
}

check(readFileSync(join(release, 'notes.md'), 'utf8').trim() !== '', `CHANGELOG.md says nothing of ${version}`);
problems.forEach(problem => console.error(`error: ${problem}`));
console.log(problems.length === 0 ? `The release ${version} is complete` : `Problems: ${problems.length}`);
process.exitCode = problems.length === 0 ? 0 : 1;
