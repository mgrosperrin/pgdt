# 01: Repo foundations

Depends on: none · Unblocks: everything · Size: M

## Goal

Give every later step the same way to build, test, document and ship: solution skeleton, build configuration, CI, a PostgreSQL test fixture, repository documents, and the permanent agent docs. No product code.

## Read first

`AGENTS.md`, `GLOSSARY.md`, all ADRs, `docs/plan/00-overview.md` (sections 4, 7, 8).

## Scope

In:

- **Build configuration**: `PGDT.slnx` (the XML solution format), `global.json` (latest .NET 10 SDK, `rollForward: latestFeature`), `Directory.Build.props/.targets`, `Directory.Packages.props` (central package management), `.editorconfig` (with analyzers at warning level and warnings as errors), `Microsoft.CodeAnalysis.BannedApiAnalyzers` with a `BannedSymbols.txt` seeded with the ambient-culture APIs that rules C9 and C13 forbid in product code (`CultureInfo.CurrentCulture`, `CultureInfo.CurrentUICulture`, culture-less `ToLower` and `ToUpper`, `string.Format` and `ToString` overloads without a format provider; step 03 extends the list for user-facing output), `.gitattributes` (LF), `nuget.config` (nuget.org plus a local feed folder `artifacts/local-feed` used later to test the SDK), reproducible-build settings. `eng/build.ps1` and `eng/build.sh` as thin wrappers around `dotnet`.
- **Test kit** `tests/PGDT.TestKit`: a `PostgresFixture` on Testcontainers.PostgreSql. `PGDT_PG_VERSIONS` selects versions (default `17`; CI sets `15,16,17,18,19`); each test gets a fresh database via `CREATE DATABASE ... TEMPLATE`; `PGDT_REQUIRE_DOCKER=1` turns a missing Docker into a failure, otherwise integration tests skip with a clear message. Trait categories `Unit`, `Integration`, `Corpus`. Verify configured for SQL, JSON and text snapshots. A smoke test per version (`SELECT version()`), proving containers for 15–19 start. Check the image tags exist for 19 and document the fallback if it does not.
- **CI** in `.github/workflows/`: `ci.yml` (build and unit tests on `windows-latest` and `ubuntu-latest`; integration matrix PostgreSQL 15–19 on Ubuntu; test results as artifacts; `dotnet format --verify-no-changes`), `codeql.yml`, and `.github/dependabot.yml` (nuget, npm, github-actions).
- **Repository documents**: `README.md` (what, why, status table, one sentence of inspiration, trademark disclaimer: PostgreSQL is a trademark of the PostgreSQL Community Association of Canada and this project is not affiliated), `CONTRIBUTING.md` (English only for code, comments, docs, commits and issues; text shown to users follows C13), `CODE_OF_CONDUCT.md` (Contributor Covenant), `SECURITY.md`, `CHANGELOG.md` (Keep a Changelog), `THIRD-PARTY-NOTICES.md` (template), issue and pull request templates (the PR template carries the C2 checklist and one C13 question: does this PR add text shown to users, and is it a Message?).
- **Agent docs**: create `docs/agents/conventions.md` and `docs/agents/testing.md` by moving rules C1–C13 and the test layers out of `docs/plan/00-overview.md` section 7 (leave a pointer there), plus `docs/agents/architecture.md` (project map from section 4, filled as steps land), `docs/agents/build-and-run.md` (how to build, run tests, run one PG version), `docs/agents/extension-points.md` (empty stub that step 03 fills). Add one pointer line per document to `AGENTS.md`, each stating what the document holds and when to read it.
- **User docs skeleton**: `docs/user/index.md` listing the planned sections.
- **Name availability report**: query public APIs (read-only) for the availability of NuGet ids `PGDT.Sdk`, `PGDT.Tool`, `PGDT.Templates`, `PGDT.Core` (and whether the `PGDT.` id prefix can be reserved), of the name `PGDT` itself as a tool, repository and product name, and of publisher or extension names on the VS Code and VS Marketplaces and Open VSX where checkable. Put the results in the PR body, not in the repo.

Out: any project under `src/` (steps 02 onward create them); publishing anything.

## Acceptance criteria

- A fresh clone builds with `dotnet build` and passes `dotnet test --filter Category=Unit` on Windows and Linux in CI.
- The integration smoke test passes on PostgreSQL 15, 16, 17, 18 and 19 in CI, or the PR explains precisely which version lacks an image and what was done.
- `AGENTS.md` pointers resolve to existing files; every file named in section 4 of the overview that this step owns exists.
- README renders and states project status honestly (planning phase).
- The banned-API check fails the build on a deliberate use of an ambient culture (show it in the PR; do not commit the offending line).

## Documentation

The files above are the deliverable. Also update `docs/plan/00-overview.md` section 7 (pointer) and your row in section 11.

## Hand-off

Produces: the pinned toolchain versions, the `PGDT.TestKit` API (fixture, snapshot helpers, traits), the CI workflow names, and the name availability results. State them in `docs/agents/build-and-run.md` and `docs/agents/testing.md`.
