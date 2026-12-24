# 20: Packages as NuGet packages, and references between projects

Depends on: 06, 08, 09, 10 · Unblocks: 21, 22, 26 · Size: L

## Goal

Pack a Package into a NuGet package and reference one from another project, so that Packages are versioned and shared through ordinary NuGet feeds and several projects can share one database: an application shell exports its Package, and each plugin references it to link to the shell's tables (foreign keys), functions and procedures (calls). This step defines what a reference means at build time and at deployment time (decisions U11, U12; ADR 0011). It runs before the CLI contract and the IDE steps so that they handle references natively.

## Read first

`docs/plan/00-overview.md`, ADR 0003, 0004, 0011, `docs/agents/sdk-and-package.md`, `docs/agents/comparison.md`, `docs/agents/deployment.md`.

## Part A: the spike (amend ADR 0011 with the findings before Part B)

Answer with a working prototype on Windows and Linux, with `dotnet build` and with Visual Studio's `msbuild.exe`:

1. **Pack.** Can `dotnet pack` (and `msbuild -t:pack`) on a `.pgproj` of this SDK produce a NuGet package holding the Package at a known path, with deterministic content, standard NuGet metadata, and dependencies on the NuGet packages the project references, in a dependency group that applies to every framework?
2. **Restore.** Does a `PackageReference` in a `.pgproj` restore through NuGet (what framework value the restore needs; how central package management, lock files, and authenticated and local feeds behave)? Check how restore treats a custom package type: prefer the default package type unless the spike shows a benefit, because an unknown type may be rejected as incompatible (the NuGet documentation does not settle this).
3. **Locate.** Which mechanism lets the SDK map a restored `PackageReference` item, with its metadata (`Mode`), to the Package file inside it: a `build/<id>.props` shipped in the package, the path of the restored package folder, or the restore assets file? Define what happens for a package with no Package, or with several.
4. **Fallback.** If the integration is unworkable, demonstrate a documented alternative (for example a target that restores NuGet packages into a folder and feeds `ArtifactReference` items) and say what the user loses.

Amend ADR 0011 (status accepted, or a superseding ADR) with the evidence.

## Part B: requirements

**Reference items.** `PackageReference`, `ProjectReference` and `ArtifactReference` all carry `Mode` (`External` default, `Merge`). Example:

```xml
<ItemGroup>
  <PackageReference Include="Contoso.Shell.Db" Version="[2.1,3.0)" />
  <ProjectReference Include="..\Shell\Shell.pgproj" Mode="Merge" />
</ItemGroup>
```

**Pack.** The SDK's pack target puts the built Package into the NuGet package, takes id, version, authors, license, readme and description from the standard NuGet properties (defaults from `PackageName` and `PackageVersion`), turns every referenced package into a dependency with its version range, and is reproducible (same inputs, same NuGet package bytes). The NuGet package contains the definition scripts inside the Package; the docs say so.

**Consume.** Resolve each `PackageReference` that holds a Package into a reference entry (with its metadata) in the build manifest and in `references.json`; a restored package that holds no Package is left alone (it is an ordinary NuGet dependency). Expose the resolved references through a design-time target so that the language server and the IDEs list them (steps 22, 24, 26).

**Semantics.**

- *Resolution*: names resolve through the `CompositeCatalog` against the directly referenced Packages, with the project's search path. Elements of a referenced Package are external: never created, altered or dropped.
- *Duplicates and ownership*: defining an element that a referenced Package also defines is an error; creating an element in a schema that a referenced Package declares with `CREATE SCHEMA` is an error that proposes a schema of the project's own, or `Merge`.
- *Provided elements*: step 08 classifies the Target's copies of referenced elements apart; here the reports, JSON and IDE data show them as "provided by" their reference.
- *Merge*: a project with `Merge` references to the shell and to plugins (a composition project) deploys all of them as one Package; test it with references from NuGet.
- *Reference preflight* (a check of the pluggable preflight of step 09): after the live catalog is read and before planning, every referenced element the project uses, found from the dependency edges (including used children such as a column behind a foreign key), must exist in the Target. A missing one blocks with a Diagnostic that names the reference, its package id and version, and the missing elements, and says to deploy that package first. A used element that exists but differs produces a warning with the before and after values of the used property. `pgdt report` lists the check results.
- *Drop guard*: with at least one reference, `dropObjectsNotInSource` without `includeSchemas` stops with a Diagnostic that proposes the schemas the project declares. Elements provided by references are never dropped, with or without the guard.

**Tooling.** `pgdt compare` and `report` JSON carry the project's references and the provided group; both schemas are versioned (C6). Document the recommended use of Package-to-Package comparison (`pgdt compare --source new.pgpac --target previous.pgpac`) in the shell's CI to spot changes that would break plugins.

Out: references to a different database (ADR 0011 explains why and what a later phase could do); installed-version tracking (forbidden by ADR 0003); exports and visibility rules that hide parts of a shell from plugins (a later feature: every element of a referenced Package is visible); the scenario where a plugin function calls a shell function, which step 14 adds to its cross-kind tests because routines land after this step.

## Acceptance

- Spike deliverables and the amended ADR exist.
- Scenario tests on PostgreSQL 15–19: a shell project (schema, table, and every kind already landed) is packed to a local feed; two plugins restore it through `PackageReference`, define tables with foreign keys to the shell's, build, and publish after the shell; each plugin converges; a second publish of the other plugin leaves the first plugin's objects untouched.
- A new shell version that removes a used column makes the plugin's build fail with a Diagnostic on the referencing statement; a new version that adds a column does not.
- Publishing a plugin before the shell is blocked by the reference preflight with the documented message and without any change to the database.
- `dropObjectsNotInSource` with a reference and no `includeSchemas` is blocked; with `includeSchemas` it drops a leftover object of the plugin's schema and leaves the shell and the other plugin alone. Deploying an empty project with the plugin's schema in `includeSchemas` and `dropObjectsNotInSource` removes the plugin.
- A composition project with `Merge` references deploys shell and plugins in one run and converges.
- Packing twice gives identical NuGet package bytes; central package management and a lock file work; `msbuild.exe` builds the same projects (trait-gated).
- The shell-and-plugins sample in `samples/` builds in CI from a local feed.

## Documentation

- `docs/user/guides/packages-and-references.md` (pack, push, reference, versions, feeds, `Mode`, what a NuGet package contains), `docs/user/guides/shell-and-plugins.md` (the pattern end to end: schema ownership, deployment order, scoping drops, removing a plugin, detecting breaking changes), update `docs/user/reference/project-file.md`, `package-format.md` and `output-formats.md`.
- `docs/agents/sdk-and-package.md` (pack and restore mechanics, findings of the spike), `docs/agents/deployment.md` (preflight, drop guard), update `AGENTS.md` pointers if needed.
- One page per new Diagnostic. `GLOSSARY.md`: confirm **Reference**, **Provided element**. `samples/shell-and-plugins/`.

## Hand-off

Produces: NuGet packing and restore for Packages, the reference semantics, the reference preflight and the drop guard, the resolved-references design-time target. The CLI contract, the language server and the IDE steps consume them.
