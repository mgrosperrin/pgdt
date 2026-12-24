# 29: Azure Pipelines extension

Depends on: 21 · Unblocks: none · Size: L

## Goal

Azure Pipelines tasks that publish a PGDT Package to a real PostgreSQL database by reusing the `pgdt` CLI, packaged as an Azure DevOps extension.

## Read first

`docs/plan/21-cli-v1-contract.md`, `docs/user/reference/cli.md`, `docs/user/reference/publish-profile.md`, `docs/agents/ci-integrations.md`.

## Requirements

- **Layout**: `integrations/azure-pipelines/` with `vss-extension.json` and one folder per task. Tasks are TypeScript on the Node execution handler that Azure Pipelines currently supports (verify the supported handler in the documentation at implementation time; prefer the newest GA one), bundled with esbuild so the VSIX stays well below the Marketplace size limit (about 50 MB at the time of writing; verify).
- **Tasks** (versioned `@1`):
  - `PgdtInstall`: install the `pgdt` CLI at a requested version (default: latest compatible), from the dotnet tool when an SDK exists, otherwise from the self-contained release build of step 21 for the agent's OS and architecture, cached across runs; adds it to the path.
  - `PgdtBuild`: build a `.pgproj` (wrapping `dotnet build`) and publish the Package and diagnostics (including SARIF) as pipeline artifacts, with problem matching so errors show in the build summary; it restores referenced NuGet packages from the feeds the pipeline can authenticate against (document the `NuGetAuthenticate` step for Azure Artifacts) and has a `pack` input that runs `dotnet pack` and publishes the NuGet package (step 20).
  - `PgdtReport`: compare a Package with a database and attach a Markdown report to the pipeline summary; fail on differences when requested.
  - `PgdtScript`: generate the Deployment script and publish it as an artifact (for manual approval flows).
  - `PgdtPublish`: apply the Package, with inputs for profile, variables, include and exclude difference ids, data-loss policy, dry run, and timeouts.
  Each task installs the CLI itself when it is missing, so a pipeline can use one task alone.
- **Authentication**: a custom service connection type "PGDT PostgreSQL" (host, port, database, user, password, SSL mode) whose secret never reaches logs, and support for Microsoft Entra ID through an Azure Resource Manager service connection (workload identity federation) by acquiring the token in the task and passing it to the CLI. A plain connection-string input is allowed from a secret variable.
- **Safety**: secrets masked in all output; the CLI is run with a minimal environment; task failure maps CLI exit codes to clear messages; deployments honour pipeline environments and approvals by design (document the recommended pipeline shape with a deployment job and an environment check).
- **Localizable text** (ADR 0010; English is the only shipped language): task metadata (`friendlyName`, descriptions, input labels, help text) and the tasks' own runtime messages use the task library's localization support (`task.json` messages, `Strings/resources.resjson/en-US`, `setResourcePath` and `loc`; verify the current layout in the task library documentation at implementation time), with no inline literals. CLI output is passed through unchanged: the tasks set no language, and users may set `PGDT_UI_LANGUAGE` in the pipeline.
- **Samples**: `integrations/azure-pipelines/samples/*.yml` for build, report on pull request, and staged publish.
- **Publishing metadata**: publisher and extension id as placeholders, `overview.md`, icon, categories, a `ci` workflow that produces the VSIX with `tfx`. Publishing itself is step 31 and the owner's accounts.

## Acceptance

Unit tests with the task library's mock test runner for each task (argument building, masking, exit-code mapping, install caching); an integration test that runs the compiled task scripts locally against a Testcontainers PostgreSQL and the real CLI for report, script and publish; the VSIX builds in CI and its manifest validates; secrets audit test (grep of captured output); a check that no task source holds a user-visible literal outside the resource files.

## Documentation

`docs/user/guides/ci-azure-pipelines.md` (install the extension, service connection setup for password and Entra, each task's inputs with examples, the recommended staged pipeline), `docs/agents/ci-integrations.md` (layout, how to test tasks, how to add a task), the Azure Pipelines section of `docs/agents/localization.md`, extension `overview.md`.

## Hand-off

Produces: the packaged extension and its samples. Step 31 publishes it.
