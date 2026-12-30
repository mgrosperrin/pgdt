import { readFileSync } from 'node:fs';
import { win32 } from 'node:path';
import { zipSync } from 'fflate';
import { beforeAll, describe, expect, test } from 'vitest';
import { type Catalog, fill, toIdentifier, translate } from '../../src/catalog.ts';
import { readScripts } from '../../src/package.ts';
import { addItem, includeOf, isSkipped, keyOf, ownerOf } from '../../src/projects.ts';

describe('the templates', () => {
  let catalog: Catalog;
  beforeAll(async () => {
    await import('../../eng/bundle.mjs');
    catalog = JSON.parse(readFileSync('dist/templates.json', 'utf8'));
  });
  const find = (id: string) => catalog.templates.find(template => template.id === id)!;

  test('are all there', () => {
    expect(catalog.templates.length).toBeGreaterThan(20);
    expect(catalog.templates.filter(({ kind }) => kind === 'project')).toHaveLength(1);
  });

  test('take the names of the user, with quotes where SQL needs them', () => {
    const files = fill(catalog, find('table'), { name: 'Order lines', schema: 'order' });

    expect([...files]).toEqual([['Order lines.sql', 'CREATE TABLE "order"."Order lines" (\n    id bigint GENERATED ALWAYS AS IDENTITY,\n    CONSTRAINT "Order lines_pkey" PRIMARY KEY (id)\n);\n']]);
  });

  test('make a project', () => {
    const files = fill(catalog, find('project'), { name: 'Shop', postgresVersion: '17' });

    expect([...files.keys()].sort()).toEqual(['.gitignore', 'Shop.pgproj']);
    expect(files.get('Shop.pgproj')).toContain(`<Project Sdk="PGDT.Sdk/${catalog.sdkVersion}">`);
    expect(files.get('Shop.pgproj')).toContain('<PostgresVersion>17</PostgresVersion>');
  });

  test('leave no placeholder', () => {
    for (const template of catalog.templates) {
      const values = Object.fromEntries([['name', template.defaultName], ...template.parameters.map(({ name, default: value }) => [name, value])]);
      expect([...fill(catalog, template, values)].flat().join('\n'), template.id).not.toContain('{{');
    }
  });

  test('never make a folder with a name', () => {
    expect([...fill(catalog, find('schema'), { name: '../a/b' }).keys()]).toEqual(['.._a_b.sql']);
  });

  test('have their texts in the language of the editor, or in English', () => {
    const template = { ...find('table'), translations: { fr: { name: 'Table PostgreSQL', parameters: { schema: 'Le schéma.' } } } };

    const french = translate(template, 'fr-ca');
    expect([french.name, french.description, french.parameters[0]!.description]).toEqual(['Table PostgreSQL', template.description, 'Le schéma.']);
    expect(translate(template, 'de')).toBe(template);
  });
});

test.each([['a', 'a'], ['A', '"A"'], ['a"b', '"a""b"'], ['é', '"é"'], ['user', '"user"'], ['1a', '"1a"']])('the identifier of %s', (name, expected) => {
  expect(toIdentifier(name, ['user'])).toBe(expected);
});

test('a script belongs to the nearest project above it', () => {
  const projects = ['/w/a/A.pgproj', '/w/a/b/B.pgproj'];

  expect(ownerOf('/w/a/x/t.sql', projects)).toBe('/w/a/A.pgproj');
  expect(ownerOf('/w/a/b/t.sql', projects)).toBe('/w/a/b/B.pgproj');
  expect(ownerOf('/w/ab/t.sql', projects)).toBeUndefined();
});

test('on Windows, the case of a path does not matter', () => {
  expect(keyOf({ path: '/C:/W/Shop.pgproj' }, 'win32')).toBe('/c:/w/shop.pgproj');
  expect(keyOf({ path: '/W/Shop.pgproj' }, 'linux')).toBe('/W/Shop.pgproj');
  expect(includeOf('c:\\w\\Shop\\Shop.pgproj', 'C:\\w\\Shell\\Shell.pgproj', win32)).toBe('../Shell/Shell.pgproj');
  expect(includeOf('c:\\w\\Shop.pgproj', 'D:\\libs\\x.pgpac', win32)).toBe('D:/libs/x.pgpac');
});

test.each([['Shop/Shop.pgproj', false], ['artifacts/x/X.pgproj', true], ['.git/x/X.pgproj', true], ['bin.pgproj', false]])('the project %s is skipped: %s', (path, expected) => {
  expect(isSkipped(path)).toBe(expected);
});

describe('a reference in a project file', () => {
  const add = (text: string) => {
    const { offset, length, text: added } = addItem(text, 'ProjectReference', '../R&D/B.pgproj')!;
    return text.slice(0, offset) + added + text.slice(offset + length);
  };

  test('goes after the others', () => {
    expect(add('<Project>\r\n  <ItemGroup>\r\n    <ProjectReference Include="a" />\r\n  </ItemGroup>\r\n</Project>'))
      .toBe('<Project>\r\n  <ItemGroup>\r\n    <ProjectReference Include="a" />\r\n    <ProjectReference Include="../R&amp;D/B.pgproj" />\r\n  </ItemGroup>\r\n</Project>');
  });

  test('or in a new group, never in a comment', () => {
    expect(add('<Project>\n  <!--\n  <ProjectReference Include="a" /> </Project> -->\n</Project>\n'))
      .toBe('<Project>\n  <!--\n  <ProjectReference Include="a" /> </Project> -->\n  <ItemGroup>\n    <ProjectReference Include="../R&amp;D/B.pgproj" />\n  </ItemGroup>\n\n</Project>\n');
  });

  test('also when the project is one tag', () => {
    expect(add('<Project Sdk="PGDT.Sdk/1.0.0" />\n')).toBe('<Project Sdk="PGDT.Sdk/1.0.0">\n  <ItemGroup>\n    <ProjectReference Include="../R&amp;D/B.pgproj" />\n  </ItemGroup>\n</Project>\n');
  });

  test('or nowhere when the file is something else', () => {
    expect(addItem('{}', 'ProjectReference', 'a')).toBeUndefined();
  });
});

test('a package gives its scripts', () => {
  const text = (value: string) => new TextEncoder().encode(value);

  expect([...readScripts(zipSync({ 'model.json': text('{}'), scripts: { 'b.sql': text('é'), a: { 'x.sql': text('1') } } }))]).toEqual([['a/x.sql', '1'], ['b.sql', 'é']]);
  expect(() => readScripts(text('not a package'))).toThrow();
});
