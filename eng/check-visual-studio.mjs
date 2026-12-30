// Usage: node eng/check-visual-studio.mjs <file.vsix>
// Looks in the extension of Visual Studio that a release would publish. check-release.mjs does it for the other artifacts.
import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';

const [, , file] = process.argv;
// The tar of Windows reads zip files, and the Bash of Git has another one, which does not.
const tar = process.platform === 'win32' ? `${process.env.SystemRoot}\\System32\\tar.exe` : 'bsdtar';
const run = (...args) => execFileSync(tar, args, { encoding: 'utf8', maxBuffer: 1 << 28 });
const entries = run('-tf', file).trim().split(/\r?\n/).map(entry => entry.replace(/^\.\//, ''));
const version = /<Version>(.*)<\/Version>/.exec(readFileSync('Directory.Build.props', 'utf8'))[1].replace(/-.*/, '');

const problems = [];
const needed = [
  'extension.vsixmanifest', 'PGDT.VisualStudio.dll', 'PGDT.VisualStudio.pkgdef', 'ProjectType.pkgdef', 'language-configuration.json', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.md',
  ...['win-x64', 'win-arm64'].flatMap(runtime => ['pgdt', 'pgdt-language-server'].map(program => `programs/${runtime}/${program}.exe`)),
];
needed.filter(entry => !entries.includes(entry)).forEach(entry => problems.push(`it does not have ${entry}`));
for (const folder of ['ProjectTemplates', 'ItemTemplates']) {
  if (!entries.some(entry => entry.startsWith(`${folder}/`) && entry.endsWith('.vstemplate'))) problems.push(`it has no ${folder}`);
}

entries.filter(entry => /(^|\/)(\.env.*|\.git|node_modules)(\/|$)|\.(pdb|pfx|pem|snk|key|user|cs)$/i.test(entry)).forEach(entry => problems.push(`it has ${entry}`));
if (!run('-xOf', file, 'extension.vsixmanifest').includes(`Id="PGDT.VisualStudio" Version="${version}"`)) problems.push(`its version is not ${version}`);

problems.forEach(problem => console.error(`error: ${file}: ${problem}`));
console.log(problems.length === 0 ? `The extension of Visual Studio ${version} is complete` : `Problems: ${problems.length}`);
process.exitCode = problems.length === 0 ? 0 : 1;
