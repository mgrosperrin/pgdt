# 28: Visual Studio compare, publish and import

Depends on: 21, 19, 26 (27 helpful) · Unblocks: none · Size: L

## Goal

Schema compare, publish and import in Visual Studio 2026, on the same CLI contract as step 25 (decision P4): the extension runs `pgdt` with `--output json` and never reimplements comparison or planning.

## Read first

`docs/plan/25-vscode-compare-publish.md` (the behaviour to match), `docs/plan/21-cli-v1-contract.md`, `docs/agents/visual-studio-extension.md`.

## Requirements

Match the VS Code feature set in Visual Studio idioms:

- **Connections**: stored in the Visual Studio credential store or the secure storage the step 26 ADR recommends; never in solution or user files. Saved connection names are usable in publish profiles.
- **Schema Compare tool window**: Source and Target selection (project, Package, connection), grouped options, a Differences tree with kind and action icons, risk badges, per-item selection, side-by-side script view in the VS diff viewer, *Update target* and *Update project* directions, saved compare sessions (`*.pgcompare.json`, shared with VS Code).
- **Publish**: a Publish dialog from the project's context menu (and from a Package), reading and saving `*.publish.json`; shows the report (data loss, roles preflight) before executing; progress, cancellation, errors mapped to the failing step; dry run; "Generate script" opens the script in an editor.
- **Import**: a wizard under File > New or the Add menu that calls `pgdt import` and opens the project.
- **CLI discovery**: the extension carries a matching `pgdt` build (x64 and arm64) so no separate installation is needed, and shows its version in the About text.
- **Localizable text** (ADR 0010): every label, tooltip, dialog text and automation name comes from resources (English only now); the extension passes Visual Studio's UI language to `pgdt` as `--locale` and shows the CLI's rendered messages unchanged; kinds, actions and risk flags arrive as stable ids in the JSON and are mapped to localized labels in the UI.
- WPF or the framework recommended by the step 26 ADR; themed with VS theme resources; keyboard accessible; screen reader names set.

## Acceptance

Integration tests or manual checklist items for compare, script, publish (with a Testcontainers PostgreSQL that the owner can start with a provided command), import, session save and reload, and cancellation; a test that no secret reaches disk or logs; a run of the full manual checklist by the owner on VS 2026 recorded in the PR.

## Documentation

`docs/user/ide/visual-studio.md` (compare, publish, import with screenshots in `docs/user/ide/images/`), `docs/agents/visual-studio-extension.md` (tool window architecture, CLI process management).

## Hand-off

Produces: the complete Visual Studio extension. Step 31 packages and publishes it.
