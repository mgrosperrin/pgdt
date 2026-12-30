import { type Host, Problem } from './host.ts';

export function required(host: Host, name: string): string {
  const value = host.input(name);
  if (value === '') {
    throw new Problem('input.missing', { input: host.nameOf(name) });
  }

  return value;
}

export function flag(host: Host, name: string): boolean {
  const value = host.input(name).toLowerCase();
  if (value !== '' && value !== 'true' && value !== 'false') {
    throw new Problem('input.boolean', { input: host.nameOf(name), value });
  }

  return value === 'true';
}

/** The options that script, report and publish share. A value never appears in the log. */
export function planArguments(host: Host): string[] {
  const result = ['--source', required(host, 'package')];
  const lines = (name: string) => host.input(name).split('\n').map(line => line.trim());
  const add = (option: string, value: string) => value === '' || result.push(option, value);
  add('--profile', host.input('profile'));
  add('--selection-file', host.input('selection-file'));
  lines('include').forEach(id => add('--include', id));
  lines('exclude').forEach(id => add('--exclude', id));
  lines('variables').forEach((line, index) => {
    if (line !== '' && !/^[^=\s]+=/.test(line)) {
      throw new Problem('input.variable', { line: index + 1, input: host.nameOf('variables') });
    }

    add('--var', line);
  });
  lines('options').forEach((line, index) => {
    if (line !== '' && !/^--[a-z][a-z-]*(=.*)?$/.test(line)) {
      throw new Problem('input.option', { line: index + 1, input: host.nameOf('options') });
    }

    if (line !== '') {
      result.push(line);
    }
  });
  if (flag(host, 'allow-data-loss')) {
    result.push('--block-on-possible-data-loss=false');
  }

  return result;
}
