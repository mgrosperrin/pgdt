# Conventions

The rules for every change, by people and by agents. Rule numbers are stable: the plan, ADRs and pull requests cite them.

- **C1 Orient.** When you implement a plan step, read `AGENTS.md`, `GLOSSARY.md`, every ADR, `docs/plan/00-overview.md`, your step, and the "Hand-off" sections of the steps you depend on.
- **C2 Method.** Write the failing test first for logic. Commit in small Conventional Commits on branch `plan/NN-slug`. Open one pull request to `main` per step; do not merge it unless the owner has told your session to (overview, section 6). The PR body lists: summary, documentation files updated, known limitations, open questions, how it was verified.
- **C3 Verify.** `dotnet build` with warnings as errors and `dotnet test` pass. Integration tests pass on PostgreSQL 17 locally and on the 15–19 matrix in CI. Slices also pass their convergence and oracle suites.
- **C4 Scope.** Do your step only. If an earlier step's area needs a change, make the smallest one and call it out in the PR. A contract change needs an ADR and updating every consumer in the same PR.
- **C5 Ambiguity.** When behaviour is observable and neither this plan nor an ADR settles it, pick the most conservative option and list it under "Open questions" in the PR. Stop and ask only when blocked on an owner-only decision.
- **C6 Contracts are versioned.** The `.pgpac` format, JSON outputs, Publish profile schema and diagnostic codes carry versions; changing one means bumping it and documenting it.
- **C7 Names and licensing.** No `SSDT`, `DacFx`, `dacpac` or `sqlproj` in code, identifiers, package metadata or user docs; the README may carry one sentence of inspiration. Third-party code or data needs a licence check and an entry in `THIRD-PARTY-NOTICES.md`.
- **C8 Baseline.** .NET 11 pinned in `global.json`, nullable enabled, warnings as errors, central package management, deterministic builds, UTF-8 and LF, `.editorconfig`. Tests use xUnit, AwesomeAssertions, Testcontainers for PostgreSQL and the snapshot helper of `PGDT.TestKit` ([testing.md](testing.md)). JSON uses System.Text.Json with source generation. Versions are pinned in `Directory.Packages.props`.
- **C9 Portable.** CI runs Windows and Linux. No path separator or culture assumptions; use ordinal comparisons and invariant culture explicitly.
- **C10 Secrets.** Passwords, tokens and connection-string secrets never appear in logs, reports, scripts, diagnostics or committed files.
- **C11 Scale.** Design for 10,000 elements: no quadratic work over element counts, streaming where data is large.
- **C12 Surface.** Types are `internal` unless another project needs them; public APIs have XML docs.
- **C13 Language and text.** Code, comments, identifiers, documentation, commit messages, issues and developer logs are English. Anything a tool shows to a user is a Message in the neutral English catalog (ADR 0010): an ID and arguments, never a sentence assembled in code and never fragments concatenated. A Message is rendered only where it is presented, with the culture passed down from the entry point; an analyzer bans ambient cultures outside test projects (`eng/BannedSymbols.txt`). Codes, command and option names, JSON keys and enum values, SARIF rule ids, SQL, Packages and Deployment scripts (comments and in-script guard text included) are never translated and never culture-dependent. Step 03 builds the catalog, the pseudo-locale and the mechanical checks; every later step adds its Messages to the catalog and tests them under the pseudo-locale.

## What the build enforces, and what it does not

- Warnings fail the build. A rule that is wrong for one line is suppressed on that line with a reason, never for a whole project.
- `eng/BannedSymbols.txt` bans ambient-culture APIs in every project whose name does not end in `.Tests`. Test projects may use them, to prove that product code ignores the ambient culture.
- **Some uses of the ambient culture are not caught.** Watch for them when the result leaves the process:
  - Text built from numbers or dates: interpolation (`$"{value}"`), concatenation (`value + "x"`), `string.Join` and `Console.Write`. Use `string.Create(CultureInfo.InvariantCulture, $"...")`.
  - Sorting strings: `Order()`, `OrderBy(x => x.Name)`, a query's `orderby`, `Array.Sort`, `List.Sort`, `SortedSet` and `SortedDictionary` compare with the ambient culture by default. Pass `StringComparer.Ordinal`.
- `eng/BannedSymbols.Console.txt` bans the console outside `PGDT.Cli`, and `eng/BannedSymbols.txt` bans creating a `Message` by hand ([localization.md](localization.md)).
- `eng/BannedSymbols.Parser.txt` bans the functions of the parser library outside `PGDT.Parsing` ([parsing.md](parsing.md)).
- XML docs are required on public APIs (CS1591). A missing one usually means the type should be `internal` (C12).

## Diagnostic codes and Message IDs

A code is `PGDT` and four digits. The first digit is the category; take the next free number in it, and never reuse one.

| Codes | Category |
|---|---|
| `PGDT0xxx` | The tool, files |
| `PGDT1xxx` | Syntax, unsupported statements |
| `PGDT2xxx` | Names, references, semantics |
| `PGDT3xxx` | Project, References, Package |
| `PGDT4xxx` | Deployment, Data loss |
| `PGDT5xxx` | Comparison, Unverifiable |
| `PGDT9xxx` | Tests of PGDT only |

The Message of a Diagnostic has the code as ID. Other Message IDs are dotted, in camelCase, from the general to the particular: `plan.dataLoss.dropColumn`.

## Dependencies

Add a version in `Directory.Packages.props`, then a `PackageReference` without a version. Read the licence first, including build-time conditions: `Verify` was dropped because its MIT package makes every build declare a paid sponsorship or a dated exemption.

A new `package.json` also needs its entry in `.github/dependabot.yml`. A dependency kept at an older version on purpose needs an `ignore` there, with the reason.

When a security alert names a package that a tool of ours brings, first update the tool. When its newest version still asks for the vulnerable one, force the corrected one with `overrides` in our `package.json`, and run what uses the tool. Dependabot does not update `overrides`: remove each one as soon as `npm audit` says nothing without it.
