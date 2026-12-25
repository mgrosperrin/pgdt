---
status: accepted
---

# Packages are shared as NuGet packages and referenced by projects of the same database

A Package (`.pgpac`) can be packed into a NuGet package and referenced from another project with a `PackageReference`, besides the `ProjectReference` and `ArtifactReference` of step 06. The use case is an application shell and its plugins: the shell exports its Package, and each plugin, deployed into the same database, references it to link to the shell's elements (a foreign key to a table, a call to a function or procedure). Every reference has a `Mode`: `External` (default) or `Merge`.

Rules:

- **Provided elements.** In compare, script and publish, the Target's copy of a referenced element is matched to the reference and reported apart. It is never a Create, Alter or Drop.
- **Reference preflight.** Before anything runs, every referenced element the project actually uses (the dependency edges say which) must exist in the Target; a missing one blocks with a Diagnostic naming the reference and the elements (typical cause: the shell was not deployed first). A used element that exists but differs is a warning with the before and after values. The check is structural because ADR 0003 forbids recording installed versions in the database.
- **Schema ownership.** A project may not create elements in a schema that a referenced Package declares with `CREATE SCHEMA`. Each schema of a shared database has one owner.
- **Drop guard.** When a project has at least one reference, `dropObjectsNotInSource` is honoured only together with an explicit `includeSchemas`; otherwise publish stops with a Diagnostic that suggests the schemas the project declares.
- **Resolution is direct.** Names resolve against directly referenced Packages only. Transitive packages are recorded in `references.json` for information.

Details that the implementation settled:

- The rule about schemas does not concern extensions, which are in no schema: two projects can both declare `citext`. A schema that no referenced Package declares, such as `public`, is open.
- Comments do not count as a difference of a used element. The preflight ignores the filters of the publish, so that `includeSchemas` cannot hide a missing element.
- With `includeSchemas`, an extension that only the Target has is not a Drop: nobody can say whose it is.
- An extension exists once for all projects. Two projects that want it in two schemas would take it from each other at each deployment, so PGDT moves it only when the Target has nothing that the Source does not know, or when the project drops all of that and so owns the database. This is `Operation.ConcernsWholeDatabase`, for later kinds that are in no schema. Updating its version is not concerned: PostgreSQL only goes forward.
- What uses a type does not name its attributes or its checks. `IElementKind.IsUsedAsWhole` says that all the parts count, and those of the types that it is made of. A missing part is a warning: the project may not need it.
- NuGet replaces a `PackageReference` by a `ProjectReference` with the same id, without a word. When the first one has a `Mode`, the build refuses it (PGDT0025).
- The drop guard is about `External` references. A project that merges everything it references owns it, like a shell. Neither can know that other projects use the database, and the guide says so.
- A transitive package has `requiredBy` in `references.json`.
- A merged Package brings its refactorlog, since the project now deploys its tables. It does not bring its pre- and post-deployment scripts.

## What the spike proved

With the .NET 11 SDK, on Linux and Windows, and with the MSBuild of Visual Studio on Windows CI (`NuGetTests`):

- NuGet restores a `PackageReference` of a `.pgproj`, because it is a project of `Microsoft.NET.Sdk`. Version ranges, central versions and lock files work.
- The NuGet package has `pgpac/<PackageId>.pgpac` and `build/<PackageId>.props`. The second one adds an item with the path of the first. NuGet imports it only for the packages that a project references itself, which is the rule "resolution is direct".
- What a user writes on the reference, such as `Mode`, is not in this file: a task joins both by the id.
- The dependency group is `.NETStandard2.0`, so a project of any framework can reference the package. It has no assembly.
- Two packs of the same project give the same bytes, thanks to `DeterministicTimestamp`, a property of the .NET 11 SDK. An older NuGet ignores it: the `.pgpac` is then still the same, not the `.nupkg`.

`ArtifactReference` stays the answer where NuGet cannot be used.

## Scope: the same database only

A reference always describes the same database as the project. PostgreSQL does not accept names qualified by another database (a session is connected to one database), so a Package describing a different database cannot be referenced by name. The documented ways to use another database from SQL are foreign tables through `postgres_fdw` and the `dblink` functions. A later phase could add an optional attribute on references (the owner suggested `externalReferenceName`) that names a foreign server, validates foreign tables against the other database's Package, and resolves environment values such as host and database name through variables. It is left out of v1 because it also needs a position on credentials: a user mapping with a password cannot appear in a Deployment script (rule C10).

## Considered options

- **Install-time version tracking in the database** to verify compatibility exactly: contradicts ADR 0003. The structural preflight replaces it, and NuGet versions give the build-time guarantee.
- **One project that merges the shell and all plugins**: supported for composition projects (`Merge`), but plugins could not then be built and released independently, which is the point of the feature.
- **References to another database in v1**: dropped by the owner to keep the scope to shell and plugins.

## Consequences

A NuGet package carries the Package, definition scripts included, so consumers can read them. "Package" in the glossary always means the `.pgpac`; a NuGet package that contains one is called a NuGet package. Restore, versions, feeds and central package management are NuGet's own. A plugin cannot add elements (an index, a trigger) to a table or schema that belongs to the shell; the shell has to offer what plugins need.
