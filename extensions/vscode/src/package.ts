import { unzipSync } from 'fflate';

/** The scripts of a Package file, by path. Nothing here uses VS Code. */
export function readScripts(data: Uint8Array): Map<string, string> {
  const files = unzipSync(data, { filter: file => file.name.startsWith('scripts/') && !file.name.endsWith('/') });
  return new Map(Object.entries(files).map(([name, content]) => [name.slice('scripts/'.length), new TextDecoder().decode(content)] as const).sort(([a], [b]) => a < b ? -1 : 1));
}
