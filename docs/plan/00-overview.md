# PGDT implementation plan: overview

Read this file first. Each numbered file in this folder (`NN-*.md`) is a self-contained prompt for one agent session. This file holds what they share: decisions, architecture, rules, and the order of work.

Status: approved by the owner. Language of the plan, code, comments, docs, commits and issues: English. The text the tools show to their users is written in English and is localizable; translations come in a later phase (decision U8, ADR 0010).

## 1. Intent

PostgreSQL Data Tools (PGDT) is an open-source equivalent of SQL Server Data Tools for PostgreSQL, built for the .NET ecosystem. A team keeps the desired structure of a database as a project of SQL scripts under source control. PGDT validates the project at build time, packages it, compares the package with live databases, and generates and applies the script that closes the gap, from the command line, from Visual Studio 2026 and VS Code, and from Azure Pipelines and GitHub Actions.

SQL Server Data Tools and its DacFx framework are an inspiration only. No shipped identifier, package name, file extension or user-facing text refers to them (see rule C7).

### The workflow

1. **Write.** The developer describes the desired final structure of the database as definition scripts, written as if creating every object on an empty database. A script says what exists, never how to get there: no migrations, no `ALTER` that changes a previous state (decision U9).
2. **Compile.** PGDT checks the syntax and every reference, and produces the Package (`.pgpac`), the desired Model. Compiling needs no database, online or otherwise.
3. **Three tools, each built on the previous one:**
   - **Compare** reads the Target database's catalog and compares it with the Package. It lists what exists only in the Package (to create), what exists only in the database (to drop), and what differs, with the value before and after.
   - **Script** turns that comparison into one SQL script that brings the database to the desired state. Order matters: foreign keys are dropped first and created last, and everything else follows dependency order.
   - **Publish** executes that script on the database, with safeguards (data-loss protection, one transaction by default).

Beyond these three, the plan adds conveniences that are not part of the core flow: extracting a Package from a database, importing a database into a project, updating a project from a database, comparing two Packages or two databases, a plan report, and a dry run. They serve the IDEs (decision U6) and are built after the core.

**Sharing.** A Package can travel inside a NuGet package and be referenced by other projects (decision U11), so that an application shell and its plugins share one database: the shell exports its Package, and each plugin references it to link to the shell's tables, functions and procedures (ADR 0011). PostgreSQL cannot query another database by name, so references always describe the same database; ADR 0011 says what a later extension could do.

## 2. Decisions

Confirmed by the owner (do not reopen; contradict only with an ADR that supersedes):

| # | Decision | Record |
|---|---|---|
| U1 | Compiling needs no database. Compare, script and publish need one connection, to the Target, whose catalog is read and compared with the Package; no shadow or auxiliary database | ADR 0001 |
| U2 | Dedicated `.pgproj` project type with MSBuild SDK `PGDT.Sdk` | ADR 0002 |
| U3 | No PGDT metadata is ever written to a Target database; the refactorlog is a project file applied statelessly | ADR 0003 |
| U4 | Roles are external references; ownership, privileges and row-level security are managed | ADR 0004 |
| U5 | PostgreSQL 15 to 19 supported | ADR 0005 |
| U6 | IDE support is complete: editor features, schema compare UI, import from a database | step 22–28 |
| U7 | Open source, public distribution (NuGet, VS Marketplace, VS Code Marketplace, Azure DevOps Marketplace, GitHub) | step 31 |
| U8 | Everything people write is in English: plan, code, comments, docs, commits, issues. The text the tools show to their users is localizable (English is the neutral source); no translation system is chosen yet, one is plugged in during a later phase | ADR 0010 |
| U9 | Definition scripts are CREATE-strict: `CREATE` plus `COMMENT`, `GRANT`, owner and the few `ALTER` forms a `CREATE` cannot express | ADR 0009 |
| U10 | Objects that exist only in the Target are always reported by compare, and kept by default; the script drops them only with `dropObjectsNotInSource` | step 09 |
| U11 | A Package can be packed into a NuGet package and referenced as such, so that an application shell and its plugins share one database: the shell exports its Package, plugins reference it to link to its objects. References to another database are out of scope for v1 | ADR 0011, step 20 |
| U12 | In a shared database, elements of referenced Packages are provided, never altered or dropped; each schema has one owning package; the existence of used referenced elements is checked before planning; `dropObjectsNotInSource` needs `includeSchemas` when references exist | ADR 0011, step 20 |

Proposed by the planner and approved with the plan (agents follow them unless an ADR says otherwise):

| # | Decision | Record |
|---|---|---|
| P1 | Element kinds are built as vertical slices behind one contract | ADR 0006 |
| P2 | The compiler runs out of process from MSBuild | ADR 0007 |
| P3 | libpg_query parses SQL, pending the step 02 spike | ADR 0008 |
| P4 | The CLI's JSON output is the contract used by IDE UIs and CI tasks; they never reimplement comparison logic | step 21 |
| P5 | The package is a deterministic zip of JSON, extension `.pgpac` | step 06 |
| P6 | Definition scripts are declarative and order-independent; one `pgdt` binary serves the SDK, the CLI and CI | step 05 |
| P7 | Tools target .NET 11 (changed from .NET 10 by the owner on 2026-12-24); the MSBuild task assembly targets `netstandard2.0` | step 01, 06 |
| P8 | Function bodies: `LANGUAGE sql` is validated strictly, PL/pgSQL is validated best-effort as warnings | step 14 |
| P9 | Column order differences never trigger a rebuild; new columns are appended | step 10 |
| P10 | Deployments run in one transaction by default; statements that cannot are isolated in their own batches | step 09 |
| P11 | The rendering language is always explicit: `--locale`, else `PGDT_UI_LANGUAGE`, else English. The IDE extensions pass their UI language. No tool reads the operating system culture implicitly, so logs stay reproducible and one language-server cache serves every client | step 03, 21, 22 |

## 3. Goals, non-goals, anti-goals

Goals:

- Declarative database projects whose build fails on any reference to an element neither defined in the project nor provided by a Reference.
- A `.pgpac` Package, a comparison between Packages, projects and live databases, and a generated, reviewable Deployment script, plus Publish.
- Packages distributed as NuGet packages and referenced by other projects, so that an application shell and its plugins share one database.
- Element coverage: schemas, extensions, tables with all constraints, sequences, indexes, types and domains, views and materialized views, functions, procedures, triggers, ownership, privileges, default privileges, row-level security, partitioning, and the rarer families in step 17.
- Visual Studio 2026 and VS Code extensions with editor features, schema compare and import.
- Azure Pipelines tasks and GitHub Actions that publish a Package.

Non-goals for v1: other database engines; versioned or imperative migrations; managing roles, tablespaces or databases themselves; data comparison and data seeding beyond post-deployment scripts; a unit-test framework for database code; a shadow-database mode; telemetry; shipping any translation or choosing a translation platform (the seam of ADR 0010 is built from the start, a later phase plugs the system in); references to another database (PostgreSQL cannot qualify names with another database, see ADR 0011).

Anti-goals (the project fails even if it technically works):

- A comparison that wrongly reports a difference and leads to a destructive script. Safety beats coverage: a construct PGDT cannot model is a Diagnostic, never silently ignored.
- A false error at build time on valid PostgreSQL. A Diagnostic of severity error must be certain.
- A build or compare whose result depends on file order, machine, locale or time. Choosing a language changes the wording of messages and nothing else.

## 4. Architecture

```mermaid
flowchart LR
  subgraph Build
    P[".pgproj + definition scripts"] --> C["pgdt compile"]
    C --> K[(".pgpac")]
  end
  subgraph Deploy
    K --> CMP["compare"]
    DB[("Live PostgreSQL")] -->|catalog reader| CMP
    CMP --> PLAN["deployment plan"]
    PLAN --> S["deployment script"]
    S -->|publish| DB
  end
```

The Package holds the Model built at compile time; at compare time the Target's `pg_catalog` is read into a Model of the same shape. Everything after that is shared by compare, script and publish.

Repository layout (a step may refine it with an ADR, but keeps the names):

```
GLOSSARY.md  AGENTS.md  README.md
docs/ { plan/  adr/  agents/  user/  schemas/ }
src/
  PGDT.Text            source text, spans, UTF-8 offset mapping
  PGDT.Parsing         ISqlParser over libpg_query: statements, tokens, PL/pgSQL, deparse
  PGDT.Core            Model, names, elements, dependency graph, diagnostics, element-kind contract
  PGDT.Catalogs        catalog packs: loader, resolution API, packed data
  PGDT.Compilation     scripts to Model: bind, expand, resolve, validate; incremental API
  PGDT.Elements        one folder per element kind (Schemas/, Tables/, Views/ ...)
  PGDT.Package         .pgpac reader and writer
  PGDT.Database        Npgsql access, catalog reading framework
  PGDT.Comparison      Model comparison, normalizers
  PGDT.Deployment      planner, script generator, executor, reports
  PGDT.Cli             the `pgdt` tool (package id PGDT.Tool)
  PGDT.LanguageServer  LSP server shared by both IDEs
  PGDT.Build           MSBuild tasks (netstandard2.0)
  PGDT.Sdk             the MSBuild SDK package layout
  PGDT.Templates       template catalog and dotnet new templates
tools/PGDT.CatalogGen  generates catalog packs from real servers
tests/                 PGDT.TestKit, unit, integration, convergence, corpus
extensions/ { vscode/  visualstudio/ }
integrations/azure-pipelines/     actions/ (GitHub Actions)     samples/     eng/
```

The element-kind contract (designed in step 03) is the extension point. A kind provides: binding of `CREATE`/`ALTER`/`COMMENT`/`GRANT` statements into Elements; reference extraction; version-aware catalog queries; normalization and per-property comparison; planning and scripting of create, alter, replace, drop and rename; data-loss and non-transactional flags; its user documentation page.

## 5. Design principles

- **Precision over recall.** Build errors must never be false. Missing a deep type error is acceptable; reporting an error on valid SQL is not. Oracle tests (real PostgreSQL) enforce it.
- **Convergence.** After a Deployment script runs, comparing again finds nothing. Convergence tests are the acceptance gate of every element kind.
- **Degrade to idempotent.** A normalization miss may cause a harmless `CREATE OR REPLACE` or `SET DEFAULT`; it must never cause a drop. Anything that could drop is decided on structure, not on normalized text.
- **Unspecified means unmanaged** for owner and privileges (ADR 0004); everything else the project states is managed, including absence.
- **Never ignore silently.** An unsupported clause is a Diagnostic. This protects against wrong diffs.
- **Determinism.** Same inputs, same bytes: packages, scripts and reports are reproducible and stably ordered.
- **Order independence.** Definition script order, file layout and statement order never change the Model.
- **Explainability.** Every Difference and every plan step can say why it exists.
- **Foreign keys last.** In a Deployment script, foreign key constraints are dropped first and created last; everything between follows dependency order. This removes most ordering cycles by construction.
- **Translatable by construction.** User-facing text is a Message (stable ID plus arguments) in a neutral English catalog, rendered only where it is presented, with an explicit culture. Machine-readable output and generated artifacts never depend on culture and are never translated (ADR 0010, rule C13).

Diagnostic codes are `PGDT` plus four digits: 0xxx tool and I/O, 1xxx syntax and unsupported statements, 2xxx references and semantics, 3xxx project, references and package, 4xxx deployment and data loss, 5xxx comparison and Unverifiable. Codes never change meaning once released.

## 6. Steps

Sizes: M a day or two of agent work, L several days, XL the largest. A step may be split into sub-PRs.

| # | Step | Size | Depends on |
|---|---|---|---|
| 01 | [Repo foundations](01-repo-foundations.md) | M | none |
| 02 | [Parser spike and parsing layer](02-parser-spike.md) | M | 01 |
| 03 | [Core model and contracts](03-core-contracts.md) | L | 02 |
| 04 | [Catalog packs](04-catalog-packs.md) | L | 03 |
| 05 | [Compiler pipeline](05-compiler-pipeline.md) | L | 03, 04 (interface only) |
| 06 | [Package, SDK and templates](06-package-and-sdk.md) | L | 05 |
| 07 | [Live catalog reader](07-live-catalog-reader.md) | M | 03 |
| 08 | [Comparison engine](08-comparison-engine.md) | L | 05, 06, 07 |
| 09 | [Deployment planner and publish](09-deployment-planner.md) | XL | 08 |
| 10 | [Sequences and tables](10-slice-tables.md) | XL | 09 |
| 11 | [Indexes](11-slice-indexes.md) | L | 10 |
| 12 | [Types and domains](12-slice-types.md) | M | 10 |
| 13 | [Views and materialized views](13-slice-views.md) | XL | 10, 11 |
| 14 | [Routines and triggers](14-slice-routines.md) | XL | 10, 12, 13 |
| 15 | [Security](15-slice-security.md) | L | 10, 13, 14 |
| 16 | [Partitioning and storage](16-slice-partitioning.md) | L | 10, 11 |
| 17 | [Other object families](17-slice-other-objects.md) | L | 10 |
| 18 | [Refactorlog and renames](18-refactorlog.md) | M | 10 |
| 19 | [Import and update-project](19-import-and-update-project.md) | L | 14 |
| 20 | [Packages as NuGet packages and references](20-packages-and-references.md) | L | 06, 08, 09, 10 |
| 21 | [CLI v1 contract](21-cli-v1-contract.md) | M | 09, 20 |
| 22 | [Language server core](22-language-server-core.md) | XL | 06, 10, 20 |
| 23 | [Language server advanced](23-language-server-advanced.md) | XL | 22, 18 |
| 24 | [VS Code extension core](24-vscode-extension-core.md) | L | 22 |
| 25 | [VS Code compare, publish, import](25-vscode-compare-publish.md) | L | 21, 19, 24 |
| 26 | [Visual Studio project system](26-visual-studio-project-system.md) | XL | 01 (spike), 06, 20 (Part B) |
| 27 | [Visual Studio language and editor](27-visual-studio-language-and-editor.md) | L | 22, 23, 26 |
| 28 | [Visual Studio compare, publish, import](28-visual-studio-compare-publish.md) | L | 21, 19, 26 |
| 29 | [Azure Pipelines extension](29-azure-pipelines.md) | L | 21 |
| 30 | [GitHub Actions](30-github-actions.md) | L | 21 |
| 31 | [Docs, samples, release](31-docs-samples-release.md) | L | 01, then progressively |
| 32 | [Hardening and compatibility](32-hardening.md) | L | all |

Steps 10–17 also follow the [slice checklist](00-slice-checklist.md), which holds what every element-kind slice must demonstrate.

Waves (steps in a wave can run in parallel once earlier waves are merged; within wave 4, step 04 lands its `ICatalog` interface first so step 05 can start):

1. 01
2. 02, and the spike half of 26
3. 03
4. 04, 05, 07
5. 06
6. 08
7. 09
8. 10
9. 11, 12, 18, 20
10. 13, 16, 17, 21, 22, 26
11. 14, 23, 24, 29, 30
12. 15, 19, 27
13. 25, 28
14. 31
15. 32

Milestones: **M0** steps 01–03 (foundation). **M1** steps 04–21 (a complete CLI: build, compare, script, publish, import, NuGet packages and references). **M2** steps 29–30 (CI). **M3** steps 22–28 (IDEs). **M4** steps 31–32 (public release). If scope must shrink, cut in this order: 28, 27, 23 (completion only), 17, 16.

**After M4: localization.** Translating the tools is a later phase, not a numbered step, because it needs the owner's choice of how translations are stored and managed (section 10). Until then every step keeps the seam of ADR 0010 and rule C13 and English is the only shipped language, so the later phase adds translated resources per surface, a completeness check in CI and a contributor guide, and touches no element kind, compiler, comparison or planner code. `docs/agents/localization.md` (created in step 03, extended by the steps that own a surface) says how each surface will receive its translations.

How to run a step: give an agent the instruction "Implement `docs/plan/NN-slug.md`". Every step ends with a pull request; the agent merges it only when the owner has told that session to, and only after a review by a different model and green CI.

## 7. Rules for every step

These rules are authoritative until step 01 moves them to `docs/agents/conventions.md` and `docs/agents/testing.md`; after that, this section keeps only a pointer.

- **C1 Orient.** Read `AGENTS.md`, `GLOSSARY.md`, every ADR, this overview, your step, and the "Hand-off" sections of the steps you depend on.
- **C2 Method.** Write the failing test first for logic. Commit in small Conventional Commits on branch `plan/NN-slug`. Open one pull request to `main` per step; do not merge it unless the owner has told your session to (section 6). The PR body lists: summary, documentation files updated, known limitations, open questions, how it was verified.
- **C3 Verify.** `dotnet build` with warnings as errors and `dotnet test` pass. Integration tests pass on PostgreSQL 17 locally and on the 15–19 matrix in CI. Slices also pass their convergence and oracle suites.
- **C4 Scope.** Do your step only. If an earlier step's area needs a change, make the smallest one and call it out in the PR. A contract change needs an ADR and updating every consumer in the same PR.
- **C5 Ambiguity.** When behaviour is observable and neither this plan nor an ADR settles it, pick the most conservative option and list it under "Open questions" in the PR. Stop and ask only when blocked on an owner-only decision.
- **C6 Contracts are versioned.** The `.pgpac` format, JSON outputs, Publish profile schema and diagnostic codes carry versions; changing one means bumping it and documenting it.
- **C7 Names and licensing.** No `SSDT`, `DacFx`, `dacpac` or `sqlproj` in code, identifiers, package metadata or user docs; the README may carry one sentence of inspiration. Third-party code or data needs a licence check and an entry in `THIRD-PARTY-NOTICES.md`.
- **C8 Baseline.** .NET 11 pinned in `global.json`, nullable enabled, warnings as errors, central package management, deterministic builds, UTF-8 and LF, `.editorconfig`. Tests use xUnit, Verify for snapshots, Testcontainers for PostgreSQL, and an assertion library with a permissive licence. JSON uses System.Text.Json with source generation. Step 01 pins exact versions.
- **C9 Portable.** CI runs Windows and Linux. No path separator or culture assumptions; use ordinal comparisons and invariant culture explicitly.
- **C10 Secrets.** Passwords, tokens and connection-string secrets never appear in logs, reports, scripts, diagnostics or committed files.
- **C11 Scale.** Design for 10,000 elements: no quadratic work over element counts, streaming where data is large.
- **C12 Surface.** Types are `internal` unless another project needs them; public APIs have XML docs.
- **C13 Language and text.** Code, comments, identifiers, documentation, commit messages, issues and developer logs are English. Anything a tool shows to a user is a Message in the neutral English catalog (ADR 0010): an ID and arguments, never a sentence assembled in code and never fragments concatenated. A Message is rendered only where it is presented, with the culture passed down from the entry point; an analyzer bans ambient cultures in product code. Codes, command and option names, JSON keys and enum values, SARIF rule ids, SQL, Packages and Deployment scripts (comments and in-script guard text included) are never translated and never culture-dependent. Step 03 builds the catalog, the pseudo-locale and the mechanical checks; every later step adds its Messages to the catalog and tests them under the pseudo-locale.

Test layers: unit; golden or snapshot (Verify) for generated scripts and outputs; oracle tests that run scripts on real PostgreSQL and require that the analyzer errors exactly where PostgreSQL does (no false errors, few misses); convergence tests; corpus tests over real-world schemas; LSP and extension tests; a manual Visual Studio checklist run by the owner. Integration tests need Docker; in CI `PGDT_REQUIRE_DOCKER=1` makes a missing Docker a failure rather than a skip.

## 8. Documentation rules

A pull request without its documentation is incomplete. Each step's "Documentation" section names the files; the layout is:

- **User docs**, `docs/user/`, English only (decision U8; the documentation is not translated), task-oriented: `index.md`, `getting-started.md`, `concepts.md`, `limitations.md`, `guides/*`, `reference/*` (project file, package format, CLI, publish profile, output formats, refactorlog), `objects/<kind>.md` (what syntax is supported, how changes are applied, what loses data), `ide/*`, and one page per Diagnostic, `diagnostics/PGDT####.md` (what it means, why, how to fix, example). Document limits honestly in `limitations.md`.
- **Agent docs**: `AGENTS.md` stays a short list of context pointers: each says what the document is and the branches that should trigger reading it, and nothing the code or config already shows. Detail lives in `docs/agents/*.md` (`architecture.md`, `conventions.md`, `testing.md`, `build-and-run.md`, `extension-points.md`, one note per area, one page per element kind under `element-kinds/`). Each fact lives in one place; link instead of repeating. Write for an agent: concrete, with the unwritten conventions, reasons and gotchas that no config file shows.
- **GLOSSARY.md**: add or sharpen a term the moment it is resolved; domain terms only, no implementation detail.
- **ADRs** (`docs/adr/`): only for decisions that are hard to reverse, surprising, and a real trade-off. Supersede instead of rewriting.
- **README and CHANGELOG**: update feature status and add a changelog entry (Keep a Changelog format) in every PR.
- **Plan hygiene**: update your row in section 11. If your step makes a later step's prompt wrong, fix that prompt in the same PR.

## 9. Risks and how the plan handles them

| Risk | Handling | Where |
|---|---|---|
| Comparing without a shadow database reports false differences on views and expressions (U1) | Convergence gate per kind, measured equality rate, Unverifiable class, degrade-to-idempotent rule | 08, 13, 32 |
| Parser wrapper lacks locations, PL/pgSQL access, or a licence | Spike first; swappable behind `ISqlParser`; fallbacks listed | 02 |
| PostgreSQL 19 syntax not parseable yet | Graceful diagnostic; upgrade path through the wrapper | ADR 0005 |
| `.pgproj` in Visual Studio needs a CPS project type that cannot be tested headlessly | Early spike, integration-test library evaluation, owner-run manual checklist, `.csproj` fallback | 26 |
| Contract flaws only visible once tables arrive | Toy-kind validation in 03; step 10 may amend with an ADR | 03, 10 |
| Parallel slices collide on shared files | Kinds found by scanning, one folder per kind, docs per kind, one-line progress rows | 03, 11 |
| Static analysis of PL/pgSQL and dynamic SQL is inherently partial | Warnings only, strict for `LANGUAGE sql`, documented in limitations | 14 |
| Native parser must ship per platform for the SDK, CLI and both IDEs | Per-RID self-contained builds and platform-specific VSIX | 02, 21, 24, 31 |
| Scope of "complete IDE" is large | Milestones and a cut order (section 6) | 22–28 |
| Name collisions on NuGet and the marketplaces for the short name PGDT; "PostgreSQL" in the long name and descriptions | Availability check in step 01; trademark disclaimer in README | 01 |
| User-facing text hard-coded in English makes the later localization a rewrite | Messages by construction from step 03, analyzer and architecture tests, pseudo-locale tests in every step, final audit | 01, 03, 32 |
| A package deployed into a database shared with others alters or drops objects it does not own | Provided elements are never touched, schema ownership, reference preflight, drop guard requiring `includeSchemas` | 20 |
| `PackageReference` on a project of a custom SDK may not restore or locate the Package as hoped | Spike first, default package type, fallback through `ArtifactReference`, ADR 0011 amended with the findings | 20 |
| Each surface localizes differently (.NET resources, VS Code bundles, Azure task resource files, `dotnet new` files; GitHub Actions has no mechanism for `action.yml`) | One English source per surface fed by the same rule; per-surface notes in `docs/agents/localization.md`; the GitHub Actions limit is documented | 21–30 |

## 10. Actions only the owner can do

Agents prepare everything and list what is missing; the owner performs: create or confirm the NuGet.org account and set up trusted publishing or an API key; create the Visual Studio Marketplace, VS Code Marketplace, Open VSX and Azure DevOps Marketplace publishers and tokens; decide whether to create a separate repository for a GitHub Marketplace listing (a listing needs `action.yml` at a repository root); optionally obtain code-signing certificates; run the Visual Studio manual checklist on VS 2026; confirm the product name (PGDT, long name PostgreSQL Data Tools) against the PostgreSQL trademark policy and reserve the `PGDT.` NuGet id prefix; add the secrets to the GitHub repository. For the later localization phase: choose how translations are stored and managed (files in the repository or a translation platform) and which languages come first.

## 11. Progress

One line per step; the agent of a step edits only its own row.

| # | Status | Pull request |
|---|---|---|
| 01 | not started | |
| 02 | not started | |
| 03 | not started | |
| 04 | not started | |
| 05 | not started | |
| 06 | not started | |
| 07 | not started | |
| 08 | not started | |
| 09 | not started | |
| 10 | not started | |
| 11 | not started | |
| 12 | not started | |
| 13 | not started | |
| 14 | not started | |
| 15 | not started | |
| 16 | not started | |
| 17 | not started | |
| 18 | not started | |
| 19 | not started | |
| 20 | not started | |
| 21 | not started | |
| 22 | not started | |
| 23 | not started | |
| 24 | not started | |
| 25 | not started | |
| 26 | not started | |
| 27 | not started | |
| 28 | not started | |
| 29 | not started | |
| 30 | not started | |
| 31 | not started | |
| 32 | not started | |
