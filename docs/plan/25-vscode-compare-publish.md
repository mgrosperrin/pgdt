# 25: VS Code compare, publish and import

Depends on: 21, 19, 24 · Unblocks: none · Size: L

## Goal

Schema compare, publish and import inside VS Code, entirely on top of the CLI contract (decision P4): the extension runs `pgdt` with `--output json` and never reimplements comparison or planning.

## Read first

`docs/plan/21-cli-v1-contract.md`, `docs/user/reference/output-formats.md`, `docs/agents/vscode-extension.md`.

## Requirements

- **Connections**: a connection manager with saved connections (name, host, port, database, user, SSL mode, auth type including Entra); passwords and tokens live only in VS Code `SecretStorage`; a connection can be referenced from a publish profile by name only.
- **Schema Compare** (webview): choose Source and Target (project, Package, or connection), options (the compare and publish options of the CLI, grouped), run; show a tree of Differences grouped by kind and schema with Create, Alter, Drop and Rename icons, filters and search, risk badges (data loss, non-transactional, Unverifiable); per-difference checkboxes; a side-by-side view of the create scripts (through a virtual document scheme and the built-in diff editor); direction: *Update target* (generate script, publish) or *Update project* (via `pgdt update-project`); the selection is passed as difference ids (step 21). Save and reload a compare session as `*.pgcompare.json` (no secrets).
- **Publish**: from a Package or the active project and a profile, with a confirmation step that shows the report (counts, data loss, roles preflight) before executing; progress and the output channel; clear failure mapped to the failing plan step; dry run action.
- **Script**: "Generate script" opens the Deployment script in an untitled editor.
- **Import**: a wizard that calls `pgdt import` and opens the new project.
- **Publish profile editing**: JSON Schema registration so `*.publish.json` gets validation and completion.
- **Robustness**: cancelable long operations, large Difference sets (10,000) stay responsive through virtualization, and every failure shows the CLI's message and exit code meaning.
- **Localizable text** (as in step 24): webview labels, wizard text, tree labels and notifications come from the `l10n` bundle and `package.nls.json`; the extension passes its language to `pgdt` as `--locale` and shows the CLI's rendered messages unchanged; kinds, actions and risk flags arrive as stable ids in the JSON and are mapped to localized labels in the UI.

## Acceptance

Integration tests against a PostgreSQL service (Testcontainers) for compare, script and publish through the UI commands (webview logic tested with a headless test of its message protocol); unit tests for tree building and selection; a test that no password reaches a file or the output channel; manual checklist items in `docs/agents/vscode-manual-test.md`.

## Documentation

`docs/user/ide/vscode.md` (compare, publish, import, connections, with screenshots checked in under `docs/user/ide/images/`), `docs/user/reference/publish-profile.md` (editor support note), `docs/agents/vscode-extension.md` (webview architecture and message protocol).

## Hand-off

Produces: the compare, publish and import experience, reusable view-model code. Step 28 reimplements the UI in Visual Studio over the same CLI contract.
