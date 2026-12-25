import type { Option } from './options.ts';
import type { Item } from './view.ts';

// The messages between the extension and the page of a comparison: docs/agents/vscode-extension.md.

export type SideName = 'source' | 'target';

/** Everything that the page shows, except the Differences, which are heavy and come apart. */
export interface State {
  source?: string;
  target?: string;
  /** What the target is: it says which buttons are there. */
  targetType?: 'project' | 'package' | 'connection';
  options: Record<string, string | boolean>;
  busy?: string;
  error?: string;
  /** What to say about the result: how many Differences, and what PGDT could not compare. */
  notes: string[];
}

export type ToPage =
  | { type: 'start'; labels: Record<string, string>; kinds: Record<string, string>; options: Option[] }
  | { type: 'state'; state: State }
  | { type: 'items'; items: Item[]; selected: string[] };

export type FromPage =
  | { type: 'ready' | 'swap' | 'compare' | 'cancel' | 'script' | 'publish' | 'updateProject' | 'save' }
  | { type: 'pick'; side: SideName }
  | { type: 'option'; name: string; value: string | boolean }
  | { type: 'select'; ids: string[]; isSelected: boolean }
  | { type: 'open'; id: string };
