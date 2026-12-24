---
status: accepted
---

# Packages are shared as NuGet packages and referenced by projects of the same database

A Package (`.pgpac`) can be packed into a NuGet package and referenced from another project with a `PackageReference`, besides the `ProjectReference` and `ArtifactReference` of step 06. The use case is an application shell and its plugins: the shell exports its Package, and each plugin, deployed into the same database, references it to link to the shell's elements (a foreign key to a table, a call to a function or procedure). Every reference has a `Mode`: `External` (default) or `Merge`.

Rules:

- **Provided elements.** In compare, script and publish, the Target's copy of a referenced element is matched to the reference and reported apart. It is never a Create, Alter or Drop.
- **Reference preflight.** Before planning, every referenced element the project actually uses (the dependency edges say which) must exist in the Target; a missing one blocks with a Diagnostic naming the reference and the elements (typical cause: the shell was not deployed first). A used element that exists but differs is a warning with the before and after values. The check is structural because ADR 0003 forbids recording installed versions in the database.
- **Schema ownership.** A project may not create elements in a schema that a referenced Package declares with `CREATE SCHEMA`. Each schema of a shared database has one owner.
- **Drop guard.** When a project has at least one reference, `dropObjectsNotInSource` is honoured only together with an explicit `includeSchemas`; otherwise publish stops with a Diagnostic that suggests the schemas the project declares.
- **Resolution is direct.** Names resolve against directly referenced Packages only. Transitive packages are recorded in `references.json` for information.

## Scope: the same database only

A reference always describes the same database as the project. PostgreSQL does not accept names qualified by another database (a session is connected to one database), so a Package describing a different database cannot be referenced by name. The documented ways to use another database from SQL are foreign tables through `postgres_fdw` and the `dblink` functions. A later phase could add an optional attribute on references (the owner suggested `externalReferenceName`) that names a foreign server, validates foreign tables against the other database's Package, and resolves environment values such as host and database name through variables. It is left out of v1 because it also needs a position on credentials: a user mapping with a password cannot appear in a Deployment script (rule C10).

## Considered options

- **Install-time version tracking in the database** to verify compatibility exactly: contradicts ADR 0003. The structural preflight replaces it, and NuGet versions give the build-time guarantee.
- **One project that merges the shell and all plugins**: supported for composition projects (`Merge`), but plugins could not then be built and released independently, which is the point of the feature.
- **References to another database in v1**: dropped by the owner to keep the scope to shell and plugins.

## Consequences

A NuGet package carries the Package, definition scripts included, so consumers can read them. "Package" in the glossary always means the `.pgpac`; a NuGet package that contains one is called a NuGet package. Restore, versions, feeds and central package management are NuGet's own; the first part of step 20 is a spike that confirms a project of this SDK restores a NuGet package and locates the Package inside it, and amends this ADR with the findings. A plugin cannot add elements (an index, a trigger) to a table or schema that belongs to the shell; the shell has to offer what plugins need.
