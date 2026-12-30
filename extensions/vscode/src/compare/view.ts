import type { Message } from '../cli.ts';

// What the comparison shows, for the extension and for its page. Nothing here uses VS Code or a page.

export type Action = 'create' | 'alter' | 'rename' | 'drop';

/** A Difference of pgdt compare --output json. */
export interface Difference extends Message {
  id: string;
  kind: Action;
  element: string;
  properties: Message[];
  risks: (Message & { kind: string })[];
  children: Difference[];
  scripts?: { before: string | null; after: string | null };
}

export interface Risk {
  /** The id of its family, such as dataLoss. */
  kind: string;
  text: string;
}

/** What the page needs of a Difference: thousands of them must stay light. */
export interface Item {
  id: string;
  action: Action;
  /** The id of the kind of element, such as table. */
  kind: string;
  /** Empty for what is in no schema. */
  schema: string;
  name: string;
  text: string;
  details: string[];
  risks: Risk[];
}

export interface Filter {
  text: string;
  /** Those to show. */
  actions: Action[];
  onlyRisks: boolean;
}

export type Row =
  | { type: 'group'; key: string; kind: string; schema: string; ids: string[]; isOpen: boolean }
  | { type: 'item'; item: Item; isLast: boolean };

/** The parts of a name such as app."Order.lines". */
export const partsOf = (name: string): string[] => [...name.matchAll(/"((?:[^"]|"")*)"|([^".(]+(?:\(.*)?)/g)].map(match => match[1]?.replaceAll('""', '"') ?? match[2]!);

/** These have no schema, whatever their name has. */
const withoutSchema = new Set(['schema', 'extension', 'event-trigger', 'role']);

/** @param known what else PGDT knows of an element: what its deployment does, and what could not be compared */
export function toItem(difference: Difference, known: ReadonlyMap<string, Risk[]> = new Map()): Item {
  const separator = difference.element.indexOf(':');
  const [kind, name] = [difference.element.slice(0, separator), difference.element.slice(separator + 1)];
  const parts = partsOf(name);
  const hasSchema = !withoutSchema.has(kind) && parts.length > 1;
  const risksOf = (one: Difference): Risk[] => [...one.risks.map(risk => ({ kind: risk.kind, text: risk.message })), ...known.get(one.element) ?? [], ...one.children.flatMap(risksOf)];
  const detailsOf = (one: Difference, margin: string): string[] => [
    ...one.properties.map(property => `${margin}${property.message}`),
    ...one.children.flatMap(child => [`${margin}${child.message}`, ...detailsOf(child, `${margin}  `)]),
  ];
  return {
    id: difference.id, action: difference.kind, kind, schema: hasSchema ? parts[0]! : '', name: hasSchema ? name.slice(name.startsWith('"') ? name.indexOf('".') + 2 : name.indexOf('.') + 1) : name,
    text: difference.message, details: detailsOf(difference, ''), risks: risksOf(difference),
  };
}

/** The lines of the list: a group for each kind and schema, and its Differences when it is open. */
export function rowsOf(items: Item[], filter: Filter, closed: ReadonlySet<string>): Row[] {
  const words = filter.text.toLowerCase().split(/\s+/).filter(word => word !== '');
  const groups = new Map<string, Item[]>();
  for (const item of items) {
    const text = `${item.kind} ${item.schema}.${item.name} ${item.text}`.toLowerCase();
    if (filter.actions.includes(item.action) && (!filter.onlyRisks || item.risks.length > 0) && words.every(word => text.includes(word))) {
      const key = `${item.kind} ${item.schema}`;
      const members = groups.get(key);
      if (members === undefined) {
        groups.set(key, [item]);
      } else {
        members.push(item);
      }
    }
  }

  return [...groups].sort(([a], [b]) => a < b ? -1 : 1).flatMap(([key, members]): Row[] => {
    const isOpen = !closed.has(key);
    return [
      { type: 'group', key, kind: members[0]!.kind, schema: members[0]!.schema, ids: members.map(({ id }) => id), isOpen },
      ...(isOpen ? members.map((item, index) => ({ type: 'item', item, isLast: index === members.length - 1 }) as const) : []),
    ];
  });
}

/** The lines that a page of some height shows, and one page more on each side. */
export function visible(count: number, rowHeight: number, scroll: number, height: number): { start: number; end: number } {
  const margin = Math.ceil(height / rowHeight);
  const first = Math.floor(scroll / rowHeight);
  return { start: Math.max(0, first - margin), end: Math.min(count, first + margin * 2 + 1) };
}

/** What starts selected: everything, except what destroys something. */
export const firstSelection = (items: Item[]): string[] => items.filter(({ action }) => action !== 'drop').map(({ id }) => id);
