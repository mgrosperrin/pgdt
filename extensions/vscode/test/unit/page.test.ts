// @vitest-environment happy-dom
import { beforeAll, expect, test } from 'vitest';
import type { FromPage, ToPage } from '../../src/compare/protocol.ts';
import type { Item } from '../../src/compare/view.ts';

const sent: FromPage[] = [];
const post = (message: ToPage) => void window.dispatchEvent(new MessageEvent('message', { data: message }));
const buttons = () => [...document.querySelectorAll('button')];
const click = (label: string) => buttons().find(button => button.textContent!.includes(label))!.click();
const item = (id: string, name: string, more: Partial<Item> = {}): Item => ({ id, action: 'create', kind: 'table', schema: 'app', name, text: `The table ${name}`, details: [], risks: [], ...more });

beforeAll(async () => {
  Object.assign(globalThis, { acquireVsCodeApi: () => ({ postMessage: (message: FromPage) => sent.push(message), getState: () => undefined, setState: () => {} }) });
  await import('../../webview/compare.ts');
  post({
    type: 'start', kinds: { table: 'Tables' }, options: [{ name: 'ignoreOwner', scope: 'compare', type: 'boolean', isOn: false, label: 'Ignore owners' }, { name: 'populateMaterializedViews', scope: 'deploy', type: 'boolean', isOn: true, label: 'Fill' }],
    labels: { compare: 'Compare', publish: 'Publish', script: 'Script', updateProject: 'Update', choose: 'Choose', save: 'Save', swap: 'Swap', source: 'Source', target: 'Target', diff: 'Diff', create: 'New', 'risk.dataLoss': 'Destroys' },
  });
  // A page without a layout has no height.
  Object.defineProperty(document.querySelector('.list')!, 'clientHeight', { value: 260 });
});

test('says that it is ready, and cannot compare nothing', () => {
  expect(sent.shift()).toEqual({ type: 'ready' });
  expect(buttons().find(button => button.textContent === 'Compare')!.disabled).toBe(true);
});

test('has the actions of its target', () => {
  post({ type: 'state', state: { source: 'a', target: 'b', targetType: 'project', options: {}, notes: [] } });
  expect(buttons().map(button => button.textContent)).toContain('Update');
  expect(buttons().map(button => button.textContent)).not.toContain('Publish');

  post({ type: 'state', state: { source: 'a', target: 'b', targetType: 'connection', options: {}, notes: ['Two'] } });
  expect(buttons().map(button => button.textContent)).toContain('Publish');
  expect(document.querySelector('.status')!.textContent).toBe('Two');
});

test('shows what pgdt does when nobody chose', () => {
  const boxes = () => [...document.querySelectorAll<HTMLInputElement>('fieldset input')].map(box => box.checked);

  post({ type: 'state', state: { source: 'a', target: 'b', targetType: 'connection', options: {}, notes: [] } });
  expect(boxes()).toEqual([false, true]);
  post({ type: 'state', state: { source: 'a', target: 'b', targetType: 'connection', options: { ignoreOwner: true, populateMaterializedViews: false }, notes: [] } });
  expect(boxes()).toEqual([true, false]);
});

test('writes names as text, and tells what the user chooses', () => {
  post({ type: 'items', items: [item('1', '<img src=x onerror=alert(1)>', { risks: [{ kind: 'dataLoss', text: 'Lost' }] }), item('2', 'b')], selected: ['1'] });

  expect(document.querySelector('img')).toBeNull();
  expect(document.querySelector('.badge')!.textContent).toBe('Destroys');
  const [group, first] = [...document.querySelectorAll<HTMLInputElement>('.row input')];
  expect([group!.indeterminate, first!.checked]).toEqual([true, true]);
  sent.length = 0;
  group!.checked = true;
  group!.onchange!(new Event('change') as never);
  expect(sent).toEqual([{ type: 'select', ids: ['1', '2'], isSelected: true }]);
  click('onerror');
  expect(document.querySelector('.details')!.textContent).toContain('⚠ Lost');
  click('Publish');
  expect(sent.at(-1)).toEqual({ type: 'publish' });
});

test('has few lines in the page, whatever the size', () => {
  post({ type: 'items', items: Array.from({ length: 10_000 }, (_, index) => item(String(index), `t${index}`)), selected: [] });

  expect(document.querySelectorAll('.row').length).toBeLessThan(60);
  expect(document.querySelector<HTMLElement>('.sizer')!.style.height).toBe(`${10_001 * 26}px`);
});
