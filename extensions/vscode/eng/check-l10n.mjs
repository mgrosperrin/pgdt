// Fails on a text of package.json that cannot be translated, and when l10n/bundle.l10n.json is not what the sources say.
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { isDeepStrictEqual } from 'node:util';

/** The texts of a manifest that people read and that are not a %key%, and the keys without a text or without a use. */
export function check(manifest, texts) {
  const problems = [];
  const used = new Set();
  const readable = /^(?:title|description|markdownDescription|name|label|contents|altText|enumDescriptions|deprecationMessage)$/;
  const visit = (value, path) => {
    if (typeof value === 'string') {
      const key = /^%(.+)%$/.exec(value)?.[1];
      if (key !== undefined) {
        used.add(key);
        if (!(key in texts)) {
          problems.push(`${path.join('.')}: no text for ${value}`);
        }
      } else if (path.length > 0 && readable.test(path.findLast(name => typeof name === 'string')) && !isName(path, value)) {
        problems.push(`${path.join('.')}: "${value}" must be a %key%`);
      }
    } else if (value !== null && typeof value === 'object') {
      Object.entries(value).forEach(([name, child]) => visit(child, [...path, Array.isArray(value) ? Number(name) : name]));
    }
  };
  visit({ description: manifest.description, capabilities: manifest.capabilities, contributes: manifest.contributes }, []);
  return [...problems, ...Object.keys(texts).filter(key => !used.has(key)).map(key => `package.nls.json: nothing uses ${key}`)];
}

/** The name of the product, and the name of a problem matcher, which is an id. */
const isName = (path, value) => value === 'PostgreSQL Data Tools' || (path[1] === 'problemMatchers' && path.at(-1) === 'name');

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  process.chdir(dirname(dirname(fileURLToPath(import.meta.url))));
  const read = path => JSON.parse(readFileSync(path, 'utf8'));
  const problems = check(read('package.json'), read('package.nls.json'));
  const folder = mkdtempSync(join(tmpdir(), 'pgdt-l10n-'));
  try {
    execFileSync(process.execPath, ['node_modules/@vscode/l10n-dev/dist/cli.js', 'export', '--outDir', folder, 'src'], { stdio: 'ignore' });
    // The order of the texts is the one in which the tool found the files.
    if (!isDeepStrictEqual(read(join(folder, 'bundle.l10n.json')), read('l10n/bundle.l10n.json'))) {
      problems.push('l10n/bundle.l10n.json is old: run "npm run l10n"');
    }
  } finally {
    rmSync(folder, { recursive: true, force: true });
  }

  problems.forEach(problem => console.error(problem));
  process.exitCode = problems.length > 0 ? 1 : 0;
}
