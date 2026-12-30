// Usage: node eng/install.mjs <file.vsix>   Installs it in .vscode-test/installed, as a user does.
import { spawnSync } from 'node:child_process';
import { rmSync } from 'node:fs';
import { resolve } from 'node:path';
import { downloadAndUnzipVSCode, resolveCliArgsFromVSCodeExecutablePath } from '@vscode/test-electron';

rmSync('.vscode-test/installed', { recursive: true, force: true });
const program = process.env.PGDT_VSCODE ?? await downloadAndUnzipVSCode('stable');
const [cli] = resolveCliArgsFromVSCodeExecutablePath(program);
const { status } = spawnSync(process.platform === 'win32' ? `"${cli}"` : cli, [
  '--no-sandbox', '--user-data-dir', resolve('.vscode-test/installed-user'), '--extensions-dir', resolve('.vscode-test/installed'), '--install-extension', resolve(process.argv[2]),
], { stdio: 'inherit', shell: process.platform === 'win32' });
process.exitCode = status ?? 1;
