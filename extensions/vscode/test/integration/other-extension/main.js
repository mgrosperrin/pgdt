// Another extension for SQL, as many people have: the scripts of PGDT must not reach it, and it must keep its own files.
const vscode = require('vscode');

exports.activate = context => {
  context.subscriptions.push(vscode.languages.registerHoverProvider('sql', { provideHover: () => new vscode.Hover('other extension') }));
};
