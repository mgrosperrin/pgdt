# Manual test of the VS Code extension

Before a release, on Windows, macOS and Linux, with the installed `.vsix` and a new profile (`code --profile-temp`).

1. Open the walkthrough **Start with PostgreSQL Data Tools**, and follow each link.
2. Without the .NET SDK in the `PATH`: **Check the Installation** says it, and a project says it in **Problems**.
3. Create a project in an empty window. Its folder opens, and the status bar shows its version of PostgreSQL.
4. Look at the views, the status bar and the colors in a light theme, a dark theme and a high contrast theme.
5. With a screen reader (Narrator, VoiceOver or Orca), go through the explorer with the keyboard: it says the kind and the name of each object.
6. Install the extension PostgreSQL of Microsoft. A `.sql` file out of a project keeps its features, and a script of a project has no double completion.
7. Open a folder without trusting it: the extension says why it does nothing.
8. Rename a table used in a PL/pgSQL body: the list of places that nobody changed opens.
9. Open a project through Remote SSH, WSL or a dev container.
