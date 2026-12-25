import type { Location } from 'vscode-languageclient';

// The methods that PGDT adds to the Language Server Protocol: docs/agents/language-server.md.
// A field that is not here can be there too: new ones come without a new version.

/** A value that never changes, and its text for people, in the language of the editor. */
export interface Labeled {
  id: string;
  label: string;
}

export interface ProjectInfo {
  uri: string;
  name: string;
  state: Labeled;
}

export interface ElementNode {
  id: string;
  name: string;
  kind: Labeled;
  location?: Location;
  children?: ElementNode[];
}

export interface KindNode {
  kind: Labeled;
  elements: ElementNode[];
}

export interface SchemaNode {
  /** Absent for the group of what is in no schema. */
  name?: string;
  label: string;
  kinds: KindNode[];
}

export interface ReferenceNode {
  kind: Labeled;
  name: string;
  version?: string;
  mode?: Labeled;
  source?: Labeled;
}

export interface ProjectModel {
  project: ProjectInfo;
  schemas: SchemaNode[];
  references: ReferenceNode[];
}

export interface BuildStatus {
  errors: number;
  warnings: number;
  output?: string;
  isOutputCurrent: boolean;
  postgresVersion: number;
}

/** The version of the protocol that this extension knows. */
export const protocolVersion = 1;
