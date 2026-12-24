# 06: Package, SDK and templates

Depends on: 05 · Unblocks: 08, 22, 26 · Size: L

## Goal

Produce the `.pgpac` Package, the `PGDT.Sdk` MSBuild SDK that builds a `.pgproj` with `dotnet build`, and the template catalog. After this step a user can create a project, build it, and get a Package.

## Read first

`docs/plan/00-overview.md`, ADR 0002, 0007, `docs/agents/compiler.md`, `docs/agents/extension-points.md`.

## Requirements

**Package** (`PGDT.Package`). A zip with: `manifest.json` (format version, package name and version, tool version, target PostgreSQL major, project options such as search path, content hashes), `model.json` (the Model), `scripts/**` (the definition scripts, original relative paths), `predeploy/` and `postdeploy/` scripts with their order recorded in the manifest, `refactorlog.json` (merged, empty until step 18), `references.json`, optionally `diagnostics.json`. Reproducible: sorted entries, fixed entry timestamps, canonical JSON, LF; the same inputs give byte-identical files. `PackageWriter` and `PackageReader` (lazy per section). The reader rejects a newer major format version and tolerates unknown optional fields. Ship JSON Schemas under `docs/schemas/` and validate against them in tests.

**References.** `ProjectReference` (another `.pgproj`, built first), `ArtifactReference` (a `.pgpac`), `ExtensionReference` (a catalog pack by extension name and version). Each project or artifact reference has a mode: `External` (default: its elements may be referenced but are not deployed) or `Merge` (its elements join this Model and are deployed). Record references in the Package. NuGet packing and `PackageReference` arrive in step 20: write reference resolution as one replaceable MSBuild target so that step can extend it.

**SDK** (`PGDT.Sdk`, a NuGet package resolved by MSBuild's SDK resolver). `Sdk.props`: default item globs (`Build` = `**/*.sql` excluding `bin`, `obj`; `PreDeploy`, `PostDeploy`, `Refactorlog` = `**/*.refactorlog.json`; `EnableDefaultItems` switch), properties `PostgresVersion` (default 18), `DefaultSchema` (`public`; it only fills `SearchPath` when that one is not set), `SearchPath`, `TreatWarningsAsErrors`, `WarningsAsErrors`, `NoWarn`, `PackageName`, `PackageVersion`, output path. `Sdk.targets`: `Build`, `Rebuild`, `Clean`, incremental build inputs and outputs, manifest generation, reference resolution, design-time targets that IDEs call to list items. The build task assembly (`PGDT.Build`, `netstandard2.0`) derives from `ToolTask`, starts `pgdt compile` as a child process found through `DOTNET_HOST_PATH` (ADR 0007), and lets MSBuild parse the canonical diagnostic lines. The task passes the UI language to `pgdt compile --locale` when MSBuild exposes one (for example `PreferredUILang`) and otherwise leaves English; its own messages (tool not found, unreadable manifest) go through MSBuild's resource-based task logging with English resources, never inline literals (C13). The SDK package carries the compiler binaries for all supported runtime identifiers. When the host found has no .NET 11 runtime (for example a machine with only the .NET 10 SDK), the task reports one clear error naming the runtime to install instead of the host's raw failure; test it. Document and script how to test the SDK from a local feed.

**Template catalog** (`PGDT.Templates`). One source of truth per template: `templates/<id>/template.json` (name, kind, parameters) and `content.sql`. Generators produce `dotnet new` templates (`pgdt-project` and an item template per catalog entry) as the NuGet package `PGDT.Templates`; steps 24 and 26 consume the same catalog for VS Code and Visual Studio. Ship templates for schema and extension now; every later slice adds its own. Template names, descriptions and parameter descriptions are user-facing text: keep them in English in the catalog, extractable per template, and have the generators emit the `dotnet new` `localize/` files once translations exist; the SQL in `content.sql` is code and stays English.

Out: publish profile (09), CLI commands other than `compile` (08 onward).

## Acceptance criteria

- `dotnet new pgdt-project` then `dotnet build` produces `bin/<config>/<name>.pgpac` on Windows and Linux; a second build is a no-op; changing one script rebuilds.
- Building the same project twice yields byte-identical packages.
- A build error appears as `file(line,col): error PGDT####` in MSBuild output; `TreatWarningsAsErrors`, `WarningsAsErrors` and `NoWarn` work from the `.pgproj`.
- `ProjectReference` in `External` and `Merge` modes, `ArtifactReference` and `ExtensionReference` each have a passing scenario.
- If Visual Studio's `msbuild.exe` is present, the same project builds with it (trait-gated test).
- Package JSON Schema validation passes; a package with a newer major format is rejected with a clear message.

## Documentation

- `docs/user/getting-started.md` (create a project, build, read the Package), `docs/user/reference/project-file.md` (every property and item), `docs/user/reference/package-format.md` (the public spec), `docs/user/guides/` troubleshooting section for build failures.
- `docs/agents/sdk-and-package.md` (layout of the SDK package, how to test locally, the template catalog format); pointer in `AGENTS.md`; update `architecture.md`.
- `docs/schemas/*.schema.json`.
- `GLOSSARY.md`: confirm **Package**, **Reference**, **Pre-deployment script** / **Post-deployment script**.

## Hand-off

Produces: `PackageWriter`/`Reader`, the SDK and its local-feed workflow, the template catalog format, the manifest consumer. Later slices add templates; step 08 reads Packages.
