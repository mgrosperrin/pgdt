// Usage: node eng/set-version.mjs <version>    (such as 1.2.0 or 1.2.0-rc.1)
//        node eng/set-version.mjs --check [<version>]   (all files must agree, with this version when there is one)
// Writes the version everywhere it is. After it: npm run bundle in actions/, whose bundle is in the repository.
import { readFileSync, writeFileSync } from 'node:fs';
import { dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

process.chdir(dirname(dirname(fileURLToPath(import.meta.url))));
const isCheck = process.argv[2] === '--check';
const wanted = isCheck ? process.argv[3] : process.argv[2];
const pattern = String.raw`\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?`;
if ((!isCheck && wanted === undefined) || (wanted !== undefined && !new RegExp(`^${pattern}$`).test(wanted))) {
  console.error('Give a version such as 1.2.0 or 1.2.0-rc.1');
  process.exit(2);
}

/** The Marketplace of VS Code only has numbers. */
const numbers = version => version.replace(/-.*/, '');
const places = [
  ['Directory.Build.props', '<Version>', '</Version>'],
  ['actions/package.json', '"version": "', '"'],
  ['integrations/azure-pipelines/package.json', '"version": "', '"'],
  ['extensions/vscode/package.json', '"version": "', '"', numbers],
  ...['shell-and-plugins', 'multi-schema', 'similar-documents', 'shop'].map(name => [`samples/${name}/global.json`, '"PGDT.Sdk": "', '"']),
  ...['getting-started', 'reference/project-file', 'guides/shell-and-plugins'].map(name => [`docs/user/${name}.md`, 'PGDT.Sdk/', '"']),
];
/** The two first versions of a lock file are the one of its package.json. */
const locks = [['actions'], ['integrations/azure-pipelines'], ['extensions/vscode', numbers]];
const current = new RegExp(`<Version>(${pattern})</Version>`).exec(readFileSync('Directory.Build.props', 'utf8'))[1];
const version = wanted ?? current;
let isWrong = false;
for (const [file, before, after, change = value => value] of places) {
  const text = readFileSync(file, 'utf8');
  // Only the first one of a package.json is its own version.
  const [found, old] = new RegExp(`${before}(${pattern})${after}`).exec(text) ?? [];
  if (found === undefined || (isCheck && old !== change(version))) {
    console.error(`${file}: ${old ?? 'no version'} instead of ${change(version)}`);
    isWrong = true;
  } else if (!isCheck) {
    writeFileSync(file, file.endsWith('.md') ? text.replaceAll(new RegExp(`${before}${pattern}${after}`, 'g'), `${before}${change(version)}${after}`) : text.replace(found, `${before}${change(version)}${after}`));
  }
}

for (const [folder, change = value => value] of locks) {
  const file = `${folder}/package-lock.json`;
  const lock = JSON.parse(readFileSync(file, 'utf8'));
  if (isCheck && [lock.version, lock.packages[''].version].some(old => old !== change(version))) {
    console.error(`${file}: ${lock.version} instead of ${change(version)}`);
    isWrong = true;
  } else if (!isCheck) {
    lock.version = lock.packages[''].version = change(version);
    writeFileSync(file, `${JSON.stringify(lock, null, 2)}\n`);
  }
}

process.exitCode = isWrong ? 1 : 0;
console.log(isCheck ? `Version ${version}` : `${current} → ${version}`);
