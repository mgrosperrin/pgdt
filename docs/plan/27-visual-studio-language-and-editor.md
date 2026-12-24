# 27: Visual Studio language and editor

Depends on: 22, 23, 26 · Unblocks: 28 · Size: L

## Goal

The editor experience in Visual Studio 2026 for definition scripts: syntax highlighting, diagnostics, completion, navigation, rename and quick fixes, all served by the language server of steps 22 and 23.

## Read first

`docs/agents/visual-studio-extension.md` (ADR from step 26), `docs/agents/language-server.md`, `docs/user/ide/` editor features page.

## Requirements

- **Language server client**: connect the server (self-contained, bundled for x64 and arm64) through the mechanism chosen in step 26's ADR (the Visual Studio language client, or the out-of-process language server provider), activated for `.sql` files that belong to a `.pgproj` in the solution only. Unrelated `.sql` files and other SQL extensions are untouched; test coexistence.
- **Syntax highlighting**: reuse the VS Code TextMate grammar if Visual Studio's TextMate support allows it; otherwise a classifier built on the server's semantic tokens. Colors follow VS theme and have high-contrast variants.
- **Features exposed**: diagnostics in the editor and the Error List (de-duplicated with build output), completion, signature help, go to definition, find all references, hover, document and workspace symbols (Navigate To), rename (preview supported), code actions as light bulbs, folding.
- **Localizable text**: the client sends Visual Studio's UI language as `locale` at initialization (decision P11), so the text the server renders follows the IDE language; the options page and the client's own messages come from resources, never literals.
- **Server lifecycle**: restart on crash, restart command, log to an Output pane, never log secrets.
- **Performance**: no UI-thread work for server calls; typing stays responsive on the 10,000-element project.
- **Options page** under Tools > Options: server log level and path override.

Out: compare, publish, import UI (28).

## Acceptance

Integration tests or manual checklist items (per step 26's findings) covering each feature above on VS 2026; a check that closing a solution stops the server; coexistence test; the extension's checklist `docs/agents/visual-studio-manual-test.md` extended and run by the owner.

## Documentation

`docs/user/ide/visual-studio.md` (editor features, troubleshooting), `docs/agents/visual-studio-extension.md` (client wiring, grammar or classifier approach).

## Hand-off

Produces: the editor integration. Step 28 adds tool windows and dialogs.
