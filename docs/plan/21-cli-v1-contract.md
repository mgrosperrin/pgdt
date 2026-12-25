# 21: CLI v1 contract

Depends on: 09, 20 (finalize after the slices you want in v1) · Unblocks: 25, 28, 29, 30 · Size: M

## Goal

Freeze the command-line tool as the product surface that the IDEs and the CI integrations rely on (decision P4): consistent commands, options, exit codes and JSON output, plus authentication, distribution and generated reference docs.

## Read first

`docs/plan/00-overview.md` (decision P4, rule C6), `docs/user/reference/cli.md` and output docs written by steps 07, 08, 09, 18, 19.

## Requirements

- **Command set**: `compile`, `extract`, `compare`, `script`, `report`, `publish`, `refactor` (step 18), `catalog extract` (writes an extension catalog pack from a live database, using step 04's library), `version`. `import` and `update-project` arrive with step 19, which must follow this contract; reserve their names, options and JSON shapes here. One consistent vocabulary: `--source`, `--target`, `--connection`, `--profile`, `--output text|json|markdown|sarif`, `--output-file`, `--verbosity`, `--no-color`, `--var`, `--locale`.
- **Partial deployment**: `--include <difference-id>` and `--exclude <difference-id>` (repeatable, or `--selection-file`) on `script`, `report` and `publish`, so an IDE can deploy the differences a user ticked; dependency completion is added automatically with an explanation.
- **Exit codes** documented and tested: 0 success, 1 build errors (wrong arguments are 4, so that a build can tell them apart), 2 differences found with `--fail-on-diff`, 3 data loss blocked, 4 tool failure.
- **JSON outputs** for every command carry `schemaVersion`; JSON Schemas under `docs/schemas/`; tests validate real outputs against them. Diagnostics also in **SARIF 2.1.0** (for GitHub code scanning). `compare` and `report` outputs list the project's References (package id, version, mode) and the `providedByReference` group (steps 08 and 20).
- **Authentication**: password (environment, standard input, `PGPASSFILE`/`.pgpass`, service file), SSL modes, and Microsoft Entra ID tokens for Azure Database for PostgreSQL through `Azure.Identity` (`--auth entra`, with managed identity, workload identity and developer credentials). No credentials in profiles.
- **Distribution**: dotnet tool `PGDT.Tool` (command `pgdt`) and self-contained single-file builds per runtime identifier (win-x64, win-arm64, linux-x64, linux-arm64, linux-musl-x64, osx-x64, osx-arm64) produced by a reusable workflow; a smoke test runs `pgdt version` on the runners that can execute them.
- No telemetry and no update check; say so in the docs.
- **Language** (ADR 0010, decision P11): global `--locale <tag>` and the `PGDT_UI_LANGUAGE` environment variable; the default is English, never the operating system culture. Command and option names, JSON keys, enum values and exit codes are never translated; help text, option descriptions, progress lines and error text are Messages. JSON diagnostics carry `code`, `messageId`, `arguments` and the rendered `message`; SARIF results carry `message.id` and `arguments` with the rule's `messageStrings`, plus `message.text` rendered for the culture.
- **Reference docs generated from the command tree**, always rendered in English; CI fails if `docs/user/reference/cli.md` is stale.

## Acceptance

Golden tests of every `--help` (in English and under the pseudo-locale, where descriptions change and command and option names do not); JSON and SARIF output validated against their schemas for every command in the matrix; exit code tests; partial deployment tests (including the automatic dependency completion explanation); Entra authentication tested with a fake credential; the stale-docs check demonstrated by a failing run.

## Documentation

`docs/user/reference/cli.md` (generated), `docs/user/reference/output-formats.md` (complete), `docs/user/guides/connecting.md` (all authentication modes), `docs/schemas/*`, `docs/agents/build-and-run.md` (how to produce the distribution builds), `docs/agents/ci-integrations.md` stub that steps 29 and 30 complete, the CLI section of `docs/agents/localization.md`.

## Hand-off

Produces: the frozen CLI contract and its schemas, distribution builds, partial-deployment selection. Steps 25, 28, 29 and 30 never reimplement logic that this contract provides.
