import assert from 'node:assert/strict';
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

/** What the user saw, except the questions of a list. */
export const shown: string[] = [];

/** Answers the questions of a command, in their order: a text, or what to look for in a list. */
export function answer(...answers: (string | vscode.Uri | (() => Promise<string>))[]): void {
  const next = () => answers.shift() ?? assert.fail('one question too many');
  Object.assign(vscode.window, {
    showInputBox: async (options: vscode.InputBoxOptions) => {
      const text = next() as string;
      assert.equal(await options.validateInput?.(text), undefined);
      return text;
    },
    showQuickPick: async (items: (string | vscode.QuickPickItem)[]) => {
      const text = next() as string;
      return items.find(item => (typeof item === 'string' ? item : item.label) === text) ?? assert.fail(`no ${text} in ${JSON.stringify(items)}`);
    },
    showOpenDialog: async () => [next()],
    showSaveDialog: async () => next(),
    // A button of a question. What only says something gets no answer.
    showWarningMessage: async (message: string, options: unknown, ...buttons: string[]) => {
      shown.push(message, typeof options === 'object' ? (options as vscode.MessageOptions).detail ?? '' : '');
      const answered = next();
      const text = typeof answered === 'function' ? await answered() : answered;
      return buttons.find(button => button === text) ?? assert.fail(`no ${text} in ${buttons}`);
    },
    showInformationMessage: async (message: string) => void shown.push(message),
    showErrorMessage: async (message: string) => void shown.push(message),
  });
}
