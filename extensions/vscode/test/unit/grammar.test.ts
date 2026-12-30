import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { beforeAll, expect, test } from 'vitest';
import oniguruma from 'vscode-oniguruma';
import textmate from 'vscode-textmate';

let grammar: textmate.IGrammar;
beforeAll(async () => {
  await oniguruma.loadWASM(readFileSync(createRequire(import.meta.url).resolve('vscode-oniguruma/release/onig.wasm')).buffer as ArrayBuffer);
  const registry = new textmate.Registry({
    onigLib: Promise.resolve({ createOnigScanner: patterns => new oniguruma.OnigScanner(patterns), createOnigString: text => new oniguruma.OnigString(text) }),
    loadGrammar: async () => textmate.parseRawGrammar(readFileSync('syntaxes/pgdt-sql.tmLanguage.json', 'utf8'), 'grammar.json'),
  });
  grammar = (await registry.loadGrammar('source.sql.pgdt'))!;
});

/** Each part of the text that has a color, with the last part of its scope. */
function tokens(text: string): string[] {
  let state = textmate.INITIAL;
  return text.split('\n').flatMap(line => {
    const result = grammar.tokenizeLine(line, state);
    state = result.ruleStack;
    const parts: { value: string; scope: string }[] = [];
    for (const { startIndex, endIndex, scopes } of result.tokens) {
      const [value, scope] = [line.slice(startIndex, endIndex), scopes.at(-1)!.replace(/\.pgdt$/, '')];
      if (parts.at(-1)?.scope === scope) {
        parts.at(-1)!.value += value;
      } else {
        parts.push({ value, scope });
      }
    }

    return parts.filter(({ value, scope }) => value.trim() !== '' && !/^(source|meta)\./.test(scope)).map(({ value, scope }) => `${value.trim()} ${scope}`);
  });
}

test('colors a statement', () => {
  expect(tokens(`CREATE TABLE app."Order" (name text DEFAULT 'it''s', data jsonb); -- note`)).toEqual([
    'CREATE keyword.other', 'TABLE keyword.other', '"Order" variable.other.quoted', 'text storage.type', 'DEFAULT keyword.other',
    "'it string.quoted.single", "'' constant.character.escape", "s' string.quoted.single", 'jsonb storage.type', '-- note comment.line.double-dash',
  ]);
});

test('colors a body until its own tag', () => {
  const all = tokens("CREATE FUNCTION f() RETURNS int LANGUAGE plpgsql AS $f$\nBEGIN\n  x := $a$ $$ text $a$;\n  RAISE NOTICE 'a';\nEND\n$f$;\nSELECT 1");

  expect(all).toContain('BEGIN keyword.control.plpgsql');
  expect(all).toContain('RAISE keyword.control.plpgsql');
  expect(all).toContain(':= keyword.operator.assignment');
  expect(all.slice(-3)).toEqual(['$f$ punctuation.definition.string.end', 'SELECT keyword.other', '1 constant.numeric']);
});

test('nests comments', () => {
  expect(tokens('/* a /* b */ c */ SELECT').at(-1)).toBe('SELECT keyword.other');
});
