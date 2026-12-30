/// <reference lib="dom" />
import type { Option } from '../src/compare/options.ts';
import type { FromPage, State, ToPage } from '../src/compare/protocol.ts';
import { type Action, type Item, rowsOf, visible } from '../src/compare/view.ts';

// The page of a comparison. It has no text of its own, and it writes what it gets as text, never as HTML.

declare function acquireVsCodeApi(): { postMessage(message: FromPage): void; getState(): { closed?: string[] } | undefined; setState(state: { closed: string[] }): void };

const vscode = acquireVsCodeApi();
const rowHeight = 26;
const actions: Action[] = ['create', 'alter', 'rename', 'drop'];
let labels: Record<string, string> = {};
let kinds: Record<string, string> = {};
let options: Option[] = [];
let state: State = { options: {}, notes: [] };
let items: Item[] = [];
let selected = new Set<string>();
let current: string | undefined;
const closed = new Set(vscode.getState()?.closed ?? []);
const filter = { text: '', actions: [...actions], onlyRisks: false };

function element<K extends keyof HTMLElementTagNameMap>(tag: K, properties: Partial<HTMLElementTagNameMap[K]> & Record<string, unknown> = {}, ...children: (Node | string)[]): HTMLElementTagNameMap[K] {
  const result = document.createElement(tag);
  for (const [name, value] of Object.entries(properties)) {
    if (name.startsWith('aria-') || name === 'role') {
      result.setAttribute(name, String(value));
    } else {
      Object.assign(result, { [name]: value });
    }
  }

  result.append(...children);
  return result;
}

const icon = (name: string) => element('span', { className: `icon ${name}`, 'aria-hidden': 'true' });
const button = (label: string, onclick: () => void, properties: Record<string, unknown> = {}) => element('button', { textContent: label, onclick, ...properties });
const send = (message: FromPage) => vscode.postMessage(message);

const sides = element('div', { className: 'sides' });
const settings = element('details', { className: 'settings' });
const commands = element('div', { className: 'commands' });
const status = element('div', { className: 'status', role: 'status' });
const search = element('div', { className: 'search' });
const sizer = element('div', { className: 'sizer', role: 'list' });
const list = element('div', { className: 'list', tabIndex: 0 }, sizer);
const details = element('pre', { className: 'details', tabIndex: 0 });
document.body.append(sides, settings, commands, status, search, list, details);

function drawState(): void {
  const isBusy = state.busy !== undefined;
  const side = (name: 'source' | 'target') => element('div', { className: 'side' },
    element('span', { className: 'title', textContent: labels[name]! }),
    button(state[name] ?? labels.choose!, () => send({ type: 'pick', side: name }), { className: 'secondary choice', disabled: isBusy, title: state[name] ?? '', 'aria-label': `${labels[name]}: ${state[name] ?? labels.choose}` }));
  sides.replaceChildren(side('source'), button('⇄', () => send({ type: 'swap' }), { className: 'secondary', disabled: isBusy, title: labels.swap, 'aria-label': labels.swap }), side('target'));

  const isReady = items.length > 0 && selected.size > 0 && !isBusy;
  commands.replaceChildren(
    isBusy ? button(labels.cancel!, () => send({ type: 'cancel' })) : button(labels.compare!, () => send({ type: 'compare' }), { disabled: state.source === undefined || state.target === undefined }),
    ...(state.targetType === 'project' ? [button(labels.updateProject!, () => send({ type: 'updateProject' }), { className: 'secondary', disabled: !isReady })]
      : [
        button(labels.script!, () => send({ type: 'script' }), { className: 'secondary', disabled: !isReady }),
        ...(state.targetType === 'connection' ? [button(labels.publish!, () => send({ type: 'publish' }), { className: 'secondary', disabled: !isReady })] : []),
      ]),
    button(labels.save!, () => send({ type: 'save' }), { className: 'secondary' }),
  );
  status.replaceChildren(...(isBusy ? [element('div', { textContent: state.busy! })] : []), ...(state.error === undefined ? [] : [element('div', { className: 'error', role: 'alert', textContent: state.error })]), ...state.notes.map(note => element('div', { textContent: note })));
}

function drawOptions(): void {
  const input = (option: Option) => {
    const value = state.options[option.name] ?? '';
    const change = (next: string | boolean) => send({ type: 'option', name: option.name, value: next });
    if (option.type === 'boolean') {
      const box = element('input', { type: 'checkbox', checked: (state.options[option.name] ?? option.isOn) === true });
      box.onchange = () => change(box.checked);
      return element('label', { className: 'check' }, box, option.label);
    }

    const field = option.type === 'choice'
      ? element('select', {}, ...option.choices!.map(choice => element('option', { value: choice.value, textContent: choice.label })))
      : element('input', { type: option.type === 'number' ? 'number' : 'text', min: '0' });
    field.value = String(value);
    field.onchange = () => change(field.value);
    return element('label', {}, option.label, field);
  };
  const group = (scope: Option['scope'], label: string) => element('fieldset', { disabled: state.busy !== undefined }, element('legend', { textContent: label }), ...options.filter(option => option.scope === scope).map(input));
  settings.replaceChildren(element('summary', { textContent: labels.options! }), group('compare', labels.optionsCompare!), group('deploy', labels.optionsDeploy!));
}

function drawSearch(): void {
  const text = element('input', { type: 'search', placeholder: labels.search!, 'aria-label': labels.search! });
  text.oninput = () => {
    filter.text = text.value;
    drawList();
  };
  const check = (label: string, name: string, isChecked: boolean, change: (isChecked: boolean) => void) => {
    const box = element('input', { type: 'checkbox', checked: isChecked });
    box.onchange = () => {
      change(box.checked);
      drawList();
    };
    return element('label', { className: 'check' }, box, icon(name), label);
  };
  search.replaceChildren(text, ...actions.map(action => check(labels[action]!, action, true, isChecked => {
    filter.actions = actions.filter(one => one === action ? isChecked : filter.actions.includes(one));
  })), check(labels.onlyRisks!, 'risk', false, isChecked => filter.onlyRisks = isChecked));
}

function select(ids: string[], isSelected: boolean): void {
  ids.forEach(id => isSelected ? selected.add(id) : selected.delete(id));
  send({ type: 'select', ids, isSelected });
  drawState();
  drawList();
}

function describe(item: Item | undefined): void {
  current = item?.id;
  details.textContent = item === undefined ? '' : [item.text, ...item.risks.map(risk => `⚠ ${risk.text}`), ...item.details].join('\n');
}

function show(item: Item): void {
  describe(item);
  drawList();
}

/** Only the lines that can be seen are in the page: a comparison can have ten thousand. */
function drawList(): void {
  const rows = rowsOf(items, filter, closed);
  const { start, end } = visible(rows.length, rowHeight, list.scrollTop, list.clientHeight);
  const focused = (document.activeElement as HTMLElement | null)?.dataset?.key;
  sizer.style.height = `${rows.length * rowHeight}px`;
  sizer.replaceChildren(...rows.slice(start, end).map((row, index) => {
    const line = element('div', { className: 'row', role: 'listitem', 'aria-setsize': rows.length, 'aria-posinset': start + index + 1 });
    line.style.top = `${(start + index) * rowHeight}px`;
    const box = element('input', { type: 'checkbox', disabled: state.busy !== undefined });
    if (row.type === 'group') {
      const count = row.ids.filter(id => selected.has(id)).length;
      Object.assign(box, { checked: count === row.ids.length, indeterminate: count > 0 && count < row.ids.length, onchange: () => select(row.ids, box.checked) });
      const name = `${kinds[row.kind] ?? row.kind}${row.schema === '' ? '' : ` · ${row.schema}`}`;
      box.setAttribute('aria-label', name);
      box.dataset.key = `box ${row.key}`;
      const toggle = button(`${row.isOpen ? '▾' : '▸'} ${name} (${row.ids.length})`, () => {
        if (row.isOpen) {
          closed.add(row.key);
        } else {
          closed.delete(row.key);
        }

        vscode.setState({ closed: [...closed] });
        drawList();
      }, { className: 'group', 'aria-expanded': String(row.isOpen) });
      toggle.dataset.key = `group ${row.key}`;
      line.append(box, toggle);
      return line;
    }

    const { item } = row;
    Object.assign(box, { checked: selected.has(item.id), onchange: () => select([item.id], box.checked) });
    box.setAttribute('aria-label', item.text);
    box.dataset.key = `box ${item.id}`;
    const open = button('', () => show(item), { className: 'item', title: item.text, ondblclick: () => send({ type: 'open', id: item.id }), 'aria-label': `${labels[item.action]}: ${item.text}` });
    open.append(icon(item.action), item.name, ...[...new Set(item.risks.map(({ kind }) => kind))].map(kind => element('span', { className: `badge ${kind}`, textContent: labels[`risk.${kind}`] ?? kind })));
    open.dataset.key = `item ${item.id}`;
    line.classList.add('child');
    line.classList.toggle('current', item.id === current);
    line.append(box, open, button(labels.diff!, () => send({ type: 'open', id: item.id }), { className: 'link', 'aria-label': `${labels.diff}: ${item.name}` }));
    return line;
  }));
  if (focused !== undefined) {
    [...sizer.querySelectorAll<HTMLElement>('[data-key]')].find(one => one.dataset.key === focused)?.focus({ preventScroll: true });
  }
}

// Up and down go from a line to the next, as in the trees of VS Code.
list.onkeydown = event => {
  if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') {
    return;
  }

  event.preventDefault();
  const buttons = [...sizer.querySelectorAll<HTMLElement>('button.group, button.item')];
  const next = buttons[Math.max(0, buttons.indexOf(document.activeElement as HTMLElement) + (event.key === 'ArrowDown' ? 1 : -1))];
  next?.focus();
};
let frame = 0;
const drawSoon = () => {
  cancelAnimationFrame(frame);
  frame = requestAnimationFrame(drawList);
};
list.onscroll = drawSoon;
new ResizeObserver(drawSoon).observe(list);

window.addEventListener('message', ({ data }: MessageEvent<ToPage>) => {
  switch (data.type) {
    case 'start':
      ({ labels, kinds, options } = data);
      drawSearch();
      drawState();
      drawOptions();
      break;
    case 'state': {
      const areOptionsNew = JSON.stringify(state.options) !== JSON.stringify(data.state.options) || state.busy === undefined !== (data.state.busy === undefined);
      ({ state } = data);
      drawState();
      if (areOptionsNew) {
        const isOpen = settings.open;
        drawOptions();
        settings.open = isOpen;
        drawList();
      }

      break;
    }

    case 'items':
      items = data.items;
      selected = new Set(data.selected);
      const shown = items.find(({ id }) => id === current);
      describe(shown);
      drawState();
      drawList();
      break;
  }
});
send({ type: 'ready' });
