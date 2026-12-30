import path from 'node:path';

// What to know about project files without the language server. Nothing here uses VS Code.

/** A path to compare with others: on Windows, C: is c:, and Shop is shop. */
export const keyOf = ({ path }: { path: string }, platform: string = process.platform): string => platform === 'win32' ? path.toLowerCase() : path;

/** Whether the language server skips a project there: the outputs of a build, and folders that start with a dot. */
export const isSkipped = (relativePath: string): boolean => relativePath.split('/').slice(0, -1).some(folder => folder.startsWith('.') || ['bin', 'obj', 'artifacts', 'node_modules'].includes(folder.toLowerCase()));

/** How a project file names another file. It is a complete path on another drive. */
export const includeOf = (project: string, target: string, { dirname, relative }: Pick<path.PlatformPath, 'dirname' | 'relative'> = path): string => relative(dirname(project), target).replaceAll('\\', '/');

const folderOf = (file: string) => file.slice(0, file.lastIndexOf('/') + 1);

/** The project of a file: the one of the nearest folder above it. Paths have slashes. */
export function ownerOf(file: string, projects: Iterable<string>): string | undefined {
  return [...projects].filter(project => file.startsWith(folderOf(project))).sort((a, b) => folderOf(b).length - folderOf(a).length || (a < b ? -1 : 1))[0];
}

/** Where to add an item in the text of a project file, and what: next to an item of the same type, or in a new group. */
export function addItem(text: string, type: string, include: string): { offset: number; length: number; text: string } | undefined {
  const item = `<${type} Include="${include.replaceAll('&', '&amp;').replaceAll('"', '&quot;').replaceAll('<', '&lt;')}" />`;
  const newLine = text.includes('\r\n') ? '\r\n' : '\n';
  // A comment keeps its length, so the places stay right.
  const code = text.replaceAll(/<!--.*?-->/gs, comment => ' '.repeat(comment.length));
  const last = [...code.matchAll(new RegExp(`^([ \\t]*)<${type}\\s[^>]*?(?:/>|>.*?</${type}\\s*>)`, 'gms'))].at(-1);
  if (last !== undefined) {
    return { offset: last.index + last[0].length, length: 0, text: `${newLine}${last[1]}${item}` };
  }

  const end = code.lastIndexOf('</Project');
  if (end >= 0) {
    return { offset: end, length: 0, text: `  <ItemGroup>${newLine}    ${item}${newLine}  </ItemGroup>${newLine}${newLine}` };
  }

  const short = /<Project\b[^>]*?(\s*\/>)/s.exec(code);
  return short === null ? undefined : { offset: short.index + short[0].length - short[1]!.length, length: short[1]!.length, text: `>${newLine}  <ItemGroup>${newLine}    ${item}${newLine}  </ItemGroup>${newLine}</Project>` };
}
