import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync } from 'node:fs';
import { delimiter, join } from 'node:path';
import { type Host, Problem } from './host.ts';
import { buildEnvironment, run } from './program.ts';

const program = process.platform === 'win32' ? 'pgdt.exe' : 'pgdt';

/** The path of pgdt: the one that is there, unless the pipeline asks for a version. */
export async function findOrInstall(host: Host, ownVersion: string, isAsked = false): Promise<string> {
  const value = host.input('version');
  const asked = value.replace(/^v/, '');
  if (asked !== '' && !/^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$/.test(asked)) {
    throw new Problem('input.version', { value, input: host.nameOf('version') });
  }

  const present = (process.env.PATH ?? '').split(delimiter).filter(folder => folder !== '').map(folder => join(folder, program)).find(existsSync);
  if (!isAsked && asked === '' && present !== undefined) {
    host.info(host.text('tool.found', { path: present }));
    return present;
  }

  const folder = await install(host, asked || ownVersion);
  host.tools.addPath(folder);
  return join(folder, program);
}

async function install(host: Host, version: string): Promise<string> {
  const cached = host.tools.find(version);
  if (cached !== '') {
    host.info(host.text('tool.cached', { version }));
    return cached;
  }

  const system = process.platform === 'win32' ? 'win' : process.platform === 'darwin' ? 'osx' : existsSync('/etc/alpine-release') ? 'linux-musl' : 'linux';
  const platform = `${system}-${process.arch}`;
  const file = `pgdt-${platform}.tar.gz`;
  const url = `${host.input('download-url') || 'https://github.com/mgrosperrin/pgdt/releases/download'}/v${version}`;
  host.info(host.text('tool.download', { version, platform }));
  let reason = `${url}/${file}`;
  try {
    const [archive, sums] = await Promise.all([host.tools.download(`${url}/${file}`), host.tools.download(`${url}/SHA256SUMS`)]);
    if (archive !== null && sums !== null) {
      const expected = readFileSync(sums, 'utf8').split('\n').map(line => line.trim().split(/\s+\*?/)).find(([, name]) => name === file)?.[0];
      if (createHash('sha256').update(readFileSync(archive)).digest('hex') !== expected?.toLowerCase()) {
        throw new Problem('tool.checksum', { file });
      }

      return await host.tools.install(archive, version);
    }

    const folder = join(host.temporary, `pgdt-tool-${version}`);
    host.info(host.text('tool.dotnet', { version }));
    mkdirSync(folder, { recursive: true });
    if ((await run(host, 'dotnet', ['tool', 'install', 'PGDT.Tool', '--version', version, '--tool-path', folder], buildEnvironment(), () => true)).code === 0) {
      return folder;
    }
  } catch (error) {
    if (error instanceof Problem) {
      throw error;
    }

    reason = (error as Error).message;
  }

  throw new Problem('tool.missing', { version, reason: `${reason.replace(/\.$/, '')}.`, input: host.nameOf('version') });
}
