import { readFileSync } from 'node:fs';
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
