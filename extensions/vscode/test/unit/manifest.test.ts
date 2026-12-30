import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, test } from 'vitest';
import { check } from '../../eng/check-l10n.mjs';

const read = (path: string) => JSON.parse(readFileSync(path, 'utf8'));
const manifest = read('package.json');

describe('the texts of the manifest', () => {
  test('can all be translated', () => {
    expect(check(manifest, read('package.nls.json'))).toEqual([]);
  });

  test.each([
    ['a title', { contributes: { commands: [{ command: 'a', title: 'Do it' }] } }, 'contributes.commands.0.title: "Do it" must be a %key%'],
    ['one of several descriptions', { contributes: { configuration: { properties: { a: { enumDescriptions: ['One'] } } } } }, 'contributes.configuration.properties.a.enumDescriptions.0: "One" must be a %key%'],
    ['a key without a text', { description: '%none%' }, 'description: no text for %none%'],
  ])('refuse %s', (_, wrong, problem) => {
    expect(check(wrong, {})).toEqual([problem]);
  });
});

test('no sentence is in the sources, outside l10n.t', () => {
  const files = ['src', 'webview'].flatMap(folder => readdirSync(folder, { recursive: true, encoding: 'utf8' }).filter(file => file.endsWith('.ts')).map(file => join(folder, file)));
  const found = files.flatMap(file => {
    const source = readFileSync(file, 'utf8').replaceAll(/^\s*(\/\/|\/?\*).*$/gm, '');
    return [...source.matchAll(/'([^'\n]*)'|"([^"\n]*)"|`([^`]*)`/g)]
      .filter(match => !/l10n\.t\(\s*(\{\s*message:\s*)?$/.test(source.slice(0, match.index)))
      .map(match => (match[1] ?? match[2] ?? match[3]!).replaceAll(/\$\{[^}]*\}/g, ''))
      .filter(value => /\p{L}{2,}[,.:]? \p{L}{2,}/u.test(value));
  });

  // A name of a product, a connection string, a page and selectors of a style sheet.
  expect(files.length).toBeGreaterThan(15);
  expect(found.filter(value => !/^(Microsoft Entra ID|Host=;.*|<!DOCTYPE html>[^]*|secondary choice|button\.group, button\.item)$/.test(value))).toEqual([]);
});

describe('the problem matcher', () => {
  const matcher = (name: string) => new RegExp(manifest.contributes.problemMatchers.find((one: { name: string }) => one.name === name).pattern.regexp);
  const script = '/w/été (1)/t.sql(3,8): error PGDT2010: The type x does not exist: y. [/w/Shop.pgproj]';
  const project = 'C:\\w\\Shop.pgproj : error NU1101: Unable to find package X. [C:\\w\\Shop.pgproj]';

  test('reads a problem of a script', () => {
    expect(matcher('pgdt').exec(script)!.slice(1)).toEqual(['/w/été (1)/t.sql', '3', '8', undefined, undefined, 'error', 'PGDT2010', 'The type x does not exist: y.']);
    expect(matcher('pgdt-project').test(script)).toBe(false);
  });

  test('reads a problem of a project', () => {
    expect(matcher('pgdt-project').exec(project)!.slice(1)).toEqual(['C:\\w\\Shop.pgproj', 'error', 'NU1101', 'Unable to find package X.']);
    expect(matcher('pgdt').test(project)).toBe(false);
    expect(matcher('pgdt-project-line').test(project)).toBe(false);
  });

  test('reads a problem at a line of a project', () => {
    const line = 'C:\\w\\Shop.pgproj(3,4): error MSB4025: The project file could not be loaded.';
    expect(matcher('pgdt-project-line').exec(line)!.slice(1)).toEqual(['C:\\w\\Shop.pgproj', '3', '4', 'error', 'MSB4025', 'The project file could not be loaded.']);
    expect(matcher('pgdt-project').test(line)).toBe(false);
  });
});
