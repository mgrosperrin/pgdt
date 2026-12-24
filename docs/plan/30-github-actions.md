# 30: GitHub Actions

Depends on: 21 · Unblocks: none · Size: L

## Goal

GitHub Actions that publish a PGDT Package to a real PostgreSQL database by reusing the `pgdt` CLI, usable straight from this repository and listable on the Marketplace.

## Read first

`docs/plan/21-cli-v1-contract.md`, `docs/user/reference/cli.md`, `docs/user/reference/publish-profile.md`, `docs/agents/ci-integrations.md`.

## Requirements

- **Layout**: one folder per action under `actions/` in this repository, used as `uses: mgrosperrin/pgdt/actions/<name>@v1`. A Marketplace listing requires `action.yml` at the root of a dedicated repository; do not create one. Provide a script and a documented procedure that mirrors the actions into such a repository on release (owner decision, section 10 of the overview).
- **Actions**: `setup-pgdt` (installs the CLI at a version, from release builds of step 21 with a dotnet tool fallback, cached with the tool cache), `build` (build a `.pgproj`, optionally `dotnet pack` it, restore referenced NuGet packages with the feed credentials documented for private feeds such as GitHub Packages, upload Package and SARIF, annotate diagnostics), `report` (compare, write the Markdown report to the job summary and optionally as a pull request comment, fail on differences when requested), `script` (generate the script as an artifact), `publish` (apply the Package; inputs for profile, variables, selection, data-loss policy, dry run, timeouts). Every action sets the CLI up itself when needed.
- **Implementation**: TypeScript Node actions bundled with the toolkit (`@actions/core`, `@actions/exec`, `@actions/tool-cache`, `@actions/cache`, `@actions/artifact`) into a committed `dist/`, with a workflow that fails when `dist/` is stale.
- **Security**: inputs for secrets are masked immediately; recommend `environment` protection and OIDC for Microsoft Entra ID in the docs and implement the token acquisition for the OIDC flow; the CLI runs with a minimal environment; no secret reaches the summary, comment or artifacts (tested).
- **Localizable text** (ADR 0010; English is the only shipped language): `action.yml` has no localization mechanism, so input and output descriptions stay English and the docs say so. The messages the actions write themselves (logs, job summary and pull request comment wording) come from one keyed English message file per action set, read through a small helper, with no inline literals. CLI output is passed through unchanged: the actions set no language, and users may set `PGDT_UI_LANGUAGE` in the workflow.
- **Samples**: `.github/workflows/` examples in `docs/user/guides/ci-github-actions.md` for build, pull request report, staged publish with an environment gate. This repository's own CI uses the actions against a PostgreSQL service container as an end-to-end test.
- **Versioning**: major tags `v1` moved on release; the docs state the policy.

## Acceptance

Unit tests (jest or vitest) for argument building, masking, summary rendering and exit-code mapping; the repository's end-to-end workflow runs `build`, `report`, `script` and `publish` against a service container and asserts convergence afterwards; the stale-`dist/` check is demonstrated; a secrets audit over captured logs; a check that no action source holds a user-visible literal outside the message file.

## Documentation

`docs/user/guides/ci-github-actions.md` (setup, each action's inputs and outputs, examples, OIDC with Entra), `docs/agents/ci-integrations.md` (layout, testing, mirroring procedure), the GitHub Actions section of `docs/agents/localization.md` (including the `action.yml` limit), action READMEs.

## Hand-off

Produces: the actions, their end-to-end workflow and the mirroring script. Step 31 releases them.
