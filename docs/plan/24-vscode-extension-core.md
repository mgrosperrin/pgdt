# 24: VS Code extension core

Depends on: 22 · Unblocks: 25 · Size: L

## Goal

The VS Code extension for creating, opening and editing a PGDT project: language support through the language server, a project explorer, templates, build integration. Compare, publish and import come in step 25.

## Read first

`docs/plan/00-overview.md`, `docs/agents/language-server.md`, `docs/agents/sdk-and-package.md` (template catalog), `docs/user/ide/` editor features page.

## Requirements

- **Package**: TypeScript, bundled with esbuild, in `extensions/vscode/`, the extension id and publisher placeholders taken from the owner's decision (use a placeholder and list it in the PR). **Platform-specific VSIX** per target (`win32-x64`, `win32-arm64`, `linux-x64`, `linux-arm64`, `alpine-x64`, `darwin-x64`, `darwin-arm64`) bundling the language server of step 22 for that target; the extension runs without a .NET installation.
- **Coexistence.** Many users have other SQL extensions. Do not take over the `sql` language for files outside a PGDT project. Attach the client to `sql` documents that belong to a discovered project, or switch those documents to a `pgsql` language mode supplied by the extension, and test that unrelated `.sql` files and other extensions are untouched.
- **Activation**: `workspaceContains:**/*.pgproj`. A first-run walkthrough: install check, create or open a project.
- **Language**: TextMate grammar for PostgreSQL SQL (keywords by version, dollar-quoted bodies with embedded PL/pgSQL highlighting, strings, comments, identifiers), language configuration (brackets, comments, folding), snippets built from the template catalog.
- **LSP client**: `vscode-languageclient` with the server's custom protocol; status bar item for the active project, target PostgreSQL version and build state; output channel; restart command.
- **Project explorer** tree view: Database projects, then schemas, then element kinds, then elements, from `pgdt/projectModel`, with a second view of files on disk and a References node per project (packages with version and mode); element actions: go to definition, copy as create script, reveal in file.
- **Commands**: New Project (from `dotnet new pgdt-project` through the template catalog, installing templates if needed), Add Item (every template of the catalog, with parameters), Build (task provider `pgdt` running `dotnet build`, with a `problemMatcher` for `file(line,col): error PGDT####: message`), Rebuild, Clean, Open Package, Add Reference (a NuGet package through `dotnet add package`, a project, or a Package file).
- **Settings**: server path override, log level; no secrets in settings.
- **Localizable text** (ADR 0010; English is the only shipped language): every string contributed in `package.json` (command titles, view names, settings descriptions, walkthrough text) is a `%key%` reference resolved from `package.nls.json`; every runtime string goes through `vscode.l10n.t` and is extracted to `l10n/bundle.l10n.json`; webviews receive their strings from the extension host and hold no literals; the client sends `vscode.env.language` as `locale` to the server (decision P11). A script run in CI fails on a literal user-visible string in `package.json` or on a stale extraction.
- **Quality**: accessible, themed (use VS Code theme tokens), telemetry-free.

Out: compare, publish, import UI (25).

## Acceptance

`@vscode/test-cli` integration tests: opening a workspace with a project starts the server and shows diagnostics; New Project, Add Item and Build commands produce the expected files and results; coexistence test with another SQL extension installed; vitest unit tests for tree and command logic kept independent of the VS Code API; the localization script fails on a deliberately added literal. Packaging a VSIX for the host platform in CI and installing it in a clean profile passes smoke tests. A manual checklist `docs/agents/vscode-manual-test.md` for what cannot be automated.

## Documentation

`docs/user/ide/vscode.md` (install, create a project, edit, build, troubleshoot), `docs/agents/vscode-extension.md` (layout, packaging per platform, tests), the VS Code section of `docs/agents/localization.md`, README for the extension, update `AGENTS.md`.

## Hand-off

Produces: the extension skeleton, packaging pipeline per platform, explorer and command infrastructure that step 25 extends.
