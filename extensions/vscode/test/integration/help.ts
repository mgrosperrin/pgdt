import * as vscode from 'vscode';

export const file = (path: string) => vscode.Uri.joinPath(vscode.workspace.workspaceFolders![0]!.uri, path);
export const write = (path: string, text: string) => vscode.workspace.fs.writeFile(file(path), new TextEncoder().encode(text));
export const read = async (path: string) => new TextDecoder().decode(await vscode.workspace.fs.readFile(file(path)));

/** Waits until something is there. The time limit of the test stops it. */
export async function find<T>(get: () => T | PromiseLike<T>): Promise<NonNullable<T>> {
  for (;;) {
    const value = await get();
    if (value && !(Array.isArray(value) && value.length === 0)) {
      return value;
    }

    await new Promise(done => setTimeout(done, 100));
  }
}

/** What the editor shows when the user points at a word. */
export async function hoverOf(document: vscode.TextDocument, word: string): Promise<string> {
  const position = document.positionAt(document.getText().indexOf(word) + 1);
  const hovers = await vscode.commands.executeCommand<vscode.Hover[]>('vscode.executeHoverProvider', document.uri, position);
  return hovers.flatMap(({ contents }) => contents).map(content => typeof content === 'string' ? content : content.value).join('\n');
}
