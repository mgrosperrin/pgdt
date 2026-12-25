import * as vscode from 'vscode';
import type { Documents } from './documents.ts';
import type { ElementNode, KindNode, ProjectModel, ReferenceNode, SchemaNode } from './protocol.ts';
import type { Server } from './server.ts';

export type Node =
  | { type: 'project'; project: vscode.Uri }
  | { type: 'schema'; project: vscode.Uri; schema: SchemaNode }
  | { type: 'kind'; project: vscode.Uri; kind: KindNode }
  | { type: 'element'; project: vscode.Uri; element: ElementNode; isTop: boolean }
  | { type: 'references'; project: vscode.Uri; references: ReferenceNode[] }
  | { type: 'reference'; reference: ReferenceNode };

const icons: Record<string, string> = {
  table: 'table', view: 'preview', 'materialized-view': 'preview', function: 'symbol-method', procedure: 'symbol-method', aggregate: 'symbol-method',
  trigger: 'zap', 'event-trigger': 'zap', index: 'list-tree', sequence: 'list-ordered', column: 'symbol-field', enum: 'symbol-enum', domain: 'symbol-class',
  'composite-type': 'symbol-structure', 'range-type': 'symbol-class', role: 'account', policy: 'shield', extension: 'extensions',
};

/** Projects, then schemas, kinds and elements, as the language server knows them. */
export class Explorer implements vscode.TreeDataProvider<Node> {
  private readonly changed = new vscode.EventEmitter<void>();
  private readonly models = new Map<string, Promise<ProjectModel | undefined>>();
  readonly onDidChangeTreeData = this.changed.event;

  constructor(private readonly server: Server, private readonly documents: Documents) {
    server.onDidChange(() => this.refresh());
    documents.onDidChange(() => this.refresh());
  }

  refresh(): void {
    this.models.clear();
    this.changed.fire();
  }

  getTreeItem(node: Node): vscode.TreeItem {
    const { Collapsed, Expanded, None } = vscode.TreeItemCollapsibleState;
    switch (node.type) {
      case 'project': {
        const known = this.server.project(node.project);
        const item = new vscode.TreeItem(known?.name ?? node.project.path.split('/').at(-1)!.replace(/\.pgproj$/, ''), this.documents.projects.size === 1 ? Expanded : Collapsed);
        item.id = node.project.toString();
        item.description = known?.state.id === 'ready' ? undefined : known?.state.label;
        item.tooltip = node.project.fsPath;
        item.iconPath = new vscode.ThemeIcon(known?.state.id === 'failed' ? 'error' : 'database');
        item.contextValue = 'project';
        return item;
      }

      case 'schema': return create(node.schema.label, Collapsed, 'symbol-namespace', node.schema.name === undefined ? 'group' : 'schema');
      case 'kind': return create(node.kind.kind.label, Collapsed, icons[node.kind.kind.id] ?? 'symbol-misc', 'kind', String(node.kind.elements.length));
      case 'element': {
        const item = create(node.element.name, node.element.children?.length ? Collapsed : None, icons[node.element.kind.id] ?? 'symbol-misc', node.isTop ? 'element' : 'part', node.isTop ? undefined : node.element.kind.label);
        item.command = node.element.location && { command: 'pgdt.goToDefinition', title: '', arguments: [node] };
        // A screen reader says what an icon shows.
        item.accessibilityInformation = { label: `${node.element.kind.label} ${node.element.name}` };
        return item;
      }

      case 'references': return create(vscode.l10n.t('References'), Collapsed, 'references', 'references', String(node.references.length));
      case 'reference': {
        const { kind, name, version, mode, source } = node.reference;
        return create(name, None, kind.id === 'extension' ? 'extensions' : 'package', 'reference', [version, kind.label, source?.label, mode?.label].filter(text => text).join(' · '));
      }
    }
  }

  async getChildren(node?: Node): Promise<Node[]> {
    switch (node?.type) {
      case undefined: return [...this.documents.projects.values()].map(project => ({ type: 'project', project }));
      case 'project': {
        const { project } = node;
        const model = await this.modelOf(project);
        return model === undefined ? [] : [{ type: 'references', project, references: model.references }, ...model.schemas.map(schema => ({ type: 'schema', project, schema }) as const)];
      }

      case 'schema': return node.schema.kinds.map(kind => ({ type: 'kind', project: node.project, kind }));
      case 'kind': return node.kind.elements.map(element => ({ type: 'element', project: node.project, element, isTop: true }));
      case 'element': return (node.element.children ?? []).map(element => ({ type: 'element', project: node.project, element, isTop: false }));
      case 'references': return node.references.map(reference => ({ type: 'reference', reference }));
      case 'reference': return [];
    }
  }

  /** Once for each change: a tree asks again each time that a node opens. */
  private modelOf(project: vscode.Uri): Promise<ProjectModel | undefined> {
    const key = project.toString();
    const model = this.models.get(key) ?? this.server.model(key);
    this.models.set(key, model);
    return model;
  }
}

function create(label: string, state: vscode.TreeItemCollapsibleState, icon: string, context: string, description?: string): vscode.TreeItem {
  const item = new vscode.TreeItem(label, state);
  item.iconPath = new vscode.ThemeIcon(icon);
  item.contextValue = context;
  item.description = description;
  return item;
}

export interface FileNode {
  uri: vscode.Uri;
  isFolder: boolean;
}

/** The files of the projects, as they are on the disk. */
export class Files implements vscode.TreeDataProvider<FileNode> {
  private readonly changed = new vscode.EventEmitter<void>();
  readonly onDidChangeTreeData = this.changed.event;

  constructor(private readonly documents: Documents) {
    documents.onDidChange(() => this.refresh());
  }

  refresh(): void {
    this.changed.fire();
  }

  getTreeItem({ uri, isFolder }: FileNode): vscode.TreeItem {
    const item = new vscode.TreeItem(uri, isFolder ? vscode.TreeItemCollapsibleState.Collapsed : vscode.TreeItemCollapsibleState.None);
    item.contextValue = isFolder ? 'folder' : 'file';
    item.command = isFolder ? undefined : { command: 'vscode.open', title: '', arguments: [uri] };
    return item;
  }

  async getChildren(node?: FileNode): Promise<FileNode[]> {
    if (node === undefined) {
      const folders = new Map([...this.documents.projects.values()].map(project => vscode.Uri.joinPath(project, '..')).map(uri => [uri.path, uri]));
      return [...folders.values()].map(uri => ({ uri, isFolder: true }));
    }

    const entries = await vscode.workspace.fs.readDirectory(node.uri);
    return entries.filter(([name]) => !['bin', 'obj', '.git'].includes(name)).map(([name, type]) => ({ uri: vscode.Uri.joinPath(node.uri, name), isFolder: (type & vscode.FileType.Directory) !== 0 }))
      .sort((a, b) => Number(b.isFolder) - Number(a.isFolder) || a.uri.path.localeCompare(b.uri.path));
  }
}
