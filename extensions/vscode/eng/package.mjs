// Usage: npm run package -- <target of VS Code>...   (such as linux-x64; without one, all of them)
// Makes a .vsix for each platform, with the language server and pgdt of artifacts/dist: eng/build.sh dist <runtime identifier>.
import { execFileSync } from 'node:child_process';
import { copyFileSync, cpSync, existsSync, rmSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const runtimes = {
  'win32-x64': 'win-x64', 'win32-arm64': 'win-arm64', 'linux-x64': 'linux-x64', 'linux-arm64': 'linux-arm64',
  'alpine-x64': 'linux-musl-x64', 'darwin-x64': 'osx-x64', 'darwin-arm64': 'osx-arm64',
};
const root = dirname(dirname(fileURLToPath(import.meta.url)));
process.chdir(root);
copyFileSync('../../LICENSE', 'LICENSE');
execFileSync(process.execPath, ['eng/bundle.mjs'], { stdio: 'inherit' });
for (const target of process.argv.length > 2 ? process.argv.slice(2) : Object.keys(runtimes)) {
  rmSync('server', { recursive: true, force: true });
  // Both have the same licenses.
  for (const program of ['pgdt-language-server', 'pgdt']) {
    const folder = join('../../artifacts/dist', `${program}-${runtimes[target]}`);
    if (!existsSync(folder)) {
      throw new Error(`There is no ${folder}. Run eng/build.sh dist ${runtimes[target]}`);
    }

    cpSync(folder, 'server', { recursive: true });
  }

  execFileSync(process.execPath, ['node_modules/@vscode/vsce/vsce', 'package', '--target', target, '--no-dependencies', '--out', `pgdt-${target}.vsix`], { stdio: 'inherit' });
}
