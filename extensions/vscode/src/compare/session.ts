// The file *.pgcompare.json: what a comparison is about, without any secret. Nothing here uses VS Code.

/** A project or a package by its path from the file, or a connection by its name. */
export type SavedSide = { type: 'project' | 'package'; path: string } | { type: 'connection'; name: string };

export interface Session {
  source?: SavedSide;
  target?: SavedSide;
  options: Record<string, string | boolean>;
  /** The Differences that the user did not want. A new one is not here, so it shows. */
  excluded: string[];
}

export const writeSession = ({ source, target, options, excluded }: Session): string =>
  `${JSON.stringify({ schemaVersion: 1, source, target, options, excluded: [...excluded].sort() }, null, 2)}\n`;

/** Reads a file that anyone could have written. Nothing when it is something else. */
export function readSession(text: string, knownOptions: readonly string[]): Session | undefined {
  let value: unknown;
  try {
    value = JSON.parse(text);
  } catch {
    return undefined;
  }

  if (typeof value !== 'object' || value === null || (value as { schemaVersion?: unknown }).schemaVersion !== 1) {
    return undefined;
  }

  const { source, target, options, excluded } = value as Record<string, unknown>;
  return {
    source: readSide(source),
    target: readSide(target),
    options: Object.fromEntries(Object.entries(typeof options === 'object' && options !== null ? options : {}).filter(([name, option]) => knownOptions.includes(name) && (typeof option === 'string' || typeof option === 'boolean'))),
    excluded: Array.isArray(excluded) ? excluded.filter((id): id is string => typeof id === 'string' && /^[0-9a-f]{16}$/.test(id)) : [],
  };
}

function readSide(value: unknown): SavedSide | undefined {
  const { type, path, name } = (value ?? {}) as Record<string, unknown>;
  return (type === 'project' || type === 'package') && typeof path === 'string' ? { type, path }
    : type === 'connection' && typeof name === 'string' ? { type, name }
    : undefined;
}
