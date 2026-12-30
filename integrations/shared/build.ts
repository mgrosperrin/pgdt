import { existsSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { type Host, Problem } from './host.ts';
import { flag, required } from './inputs.ts';
import { buildEnvironment, check, run } from './program.ts';
import { findOrInstall } from './tool.ts';

export async function build(host: Host, version: string): Promise<void> {
  const project = resolve(required(host, 'project'));
  const [hasSarif, hasPack] = [flag(host, 'sarif'), flag(host, 'pack')];
  const configuration = host.input('configuration') || 'Release';
  const env = buildEnvironment();
  // MSBuild says each problem again at the end.
  const said = new Set<string>();
  const dotnet = (...args: string[]) => run(host, 'dotnet', args, env, line => !/: (error|warning) /.test(line) || (!said.has(line.trim()) && said.add(line.trim()) !== undefined));
  const keep = async (file: string, suffix: string) => {
    if (host.input('artifact') !== '') {
      await host.upload(host.input('artifact') + suffix, file);
    }
  };

  host.showProblems();
  const { code } = await dotnet('build', project, '--configuration', configuration);
  const { output } = await run(host, 'dotnet', ['msbuild', project, `-p:Configuration=${configuration}`, '-getProperty:TargetPath', '-getProperty:PgdtBuildManifest'], env);
  const properties = readProperties(output);
  const manifest = properties.PgdtBuildManifest ? resolve(dirname(project), properties.PgdtBuildManifest.replaceAll('\\', '/')) : '';
  if (hasSarif && existsSync(manifest)) {
    await writeSarif(host, await findOrInstall(host, version), manifest);
  }

  if (code !== 0) {
    throw new Problem('build.failed');
  }

  const file = properties.TargetPath!;
  host.info(host.text('build.package', { path: file }));
  host.output('package', file);
  await keep(file, '');
  if (hasPack) {
    const folder = mkdtempSync(join(host.temporary, 'pgdt-nuget-'));
    if ((await dotnet('pack', project, '--configuration', configuration, '--no-build', '--output', folder)).code !== 0) {
      throw new Problem('build.failed');
    }

    const nuget = join(folder, readdirSync(folder).find(name => name.endsWith('.nupkg'))!);
    host.info(host.text('build.package', { path: nuget }));
    host.output('nuget-package', nuget);
    await keep(nuget, '-nuget');
  }
}

async function writeSarif(host: Host, program: string, manifest: string): Promise<void> {
  const folder = mkdtempSync(join(host.temporary, 'pgdt-sarif-'));
  // It compiles again, maybe with another version: the package of the build must stay. The paths of a manifest start in its folder.
  const copy = `${manifest}.sarif.json`;
  writeFileSync(copy, JSON.stringify({ ...JSON.parse(readFileSync(manifest, 'utf8')) as object, output: join(folder, 'unused.pgpac') }));
  try {
    // The paths of the document start in the current folder: the root of the repository.
    const { code, output } = await run(host, program, ['compile', '--manifest', copy, '--output', 'sarif'], buildEnvironment());
    if (code !== 1) {
      check(host, code);
    }

    const file = join(folder, 'pgdt.sarif');
    writeFileSync(file, output);
    host.output('sarif', file);
  } finally {
    rmSync(copy, { force: true });
  }
}

function readProperties(json: string): Record<string, string | undefined> {
  try {
    return (JSON.parse(json) as { Properties?: Record<string, string> }).Properties ?? {};
  } catch {
    // The project cannot be read, and the build said so.
    return {};
  }
}
