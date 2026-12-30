# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project will follow [Semantic Versioning](https://semver.org/) from its first release.

## [Unreleased]

### Added

- Repository foundations: build configuration, continuous integration, PostgreSQL test kit, contributor and agent documentation.
- SQL parsing layer, with the grammar of PostgreSQL 18: statements, tokens, error positions, PL/pgSQL bodies and deparsing.
- Core model: elements, names, dependencies, Diagnostics, options, localizable messages and the contract of element kinds.
- Catalog packs of PostgreSQL 15 to 19, of the extensions of its official distribution and of pgvector.
- Compiler: definition scripts become a checked model, whatever the order of files, with a Diagnostic and advice for each statement that does not describe a final state. The command `pgdt compile` runs it.
- Schemas and extensions.
- Packages (`.pgpac`), and references to other projects, to packages and to extensions.
- `PGDT.Sdk`: builds a database project with `dotnet build` or MSBuild.
- `PGDT.Templates`: `dotnet new` templates of a project, a schema, an extension, a sequence, a type, a domain, a collation, a table, a partitioned table, an index, extended statistics, a view, a materialized view, a function, a procedure, an aggregate, a trigger, an event trigger and a policy.
- `pgdt extract`: reads the structure of a database, from PostgreSQL 15 to 19, and writes it as a package.
- `pgdt compare`: says what is different between two packages, projects or databases, as text, Markdown or JSON.
- `pgdt script`, `pgdt report` and `pgdt publish`: change a database so that it has the structure of a project, in the right order, in a transaction, and without destroying data unless you accept it. Publish profiles hold the options of an environment.
- Sequences, and tables with their columns: types, collations, default values, identity, `serial` and generated columns.
- Primary keys, unique constraints, checks and foreign keys, with the names that PostgreSQL gives, and tables that reference each other. `CREATE TABLE ... (LIKE ...)`.
- Indexes with every method, expressions, conditions, operator classes and storage parameters, `EXCLUDE` constraints, and `WITHOUT OVERLAPS` and `PERIOD` with PostgreSQL 18. The option `createIndexesConcurrently` creates them without stopping those who write in the tables.
- Partitioned tables with their partitions, on several levels, and `INHERITS`. A deployment attaches and detaches partitions without losing their rows. `UNLOGGED`, storage parameters, tablespaces, access methods, `STORAGE`, `COMPRESSION`, `SET STATISTICS` and `REPLICA IDENTITY`.
- Enumerations, composite types, ranges and domains. A type that PostgreSQL cannot change is replaced next to the old one, and the columns that use it are converted. The option `replaceEnums` accepts this for enumerations.
- Packages in NuGet packages: `dotnet pack` makes one from a database project, and `PackageReference` uses it. A deployment checks first that the target has what the project uses of its references, so that an application shell and its plugins can share a database.
- Views and materialized views, with a check of every table and column that their queries use, and a comparison of what the queries mean and not of their text. The option `populateMaterializedViews` creates materialized views without their data.
- Functions and procedures, in any language that the server or a referenced extension has. The body of a function in SQL is checked with its tables, columns and result. A deployment keeps what uses a function, and creates functions that call each other.
- Triggers of tables, views and partitioned tables, with their condition, their state and `CONSTRAINT TRIGGER`.
- Collations, with the providers `libc`, `icu` and `builtin`. The columns that use a collation move to its new version.
- Aggregates, whose functions are found from the types of their arguments. What uses an aggregate stays when PostgreSQL can replace it.
- Event triggers, which come after the other changes of a deployment.
- Extended statistics on columns and expressions, with `SET STATISTICS`.
- Warnings about the tables, columns and functions that do not exist in the bodies in PL/pgSQL, and about the names that are both a column and a variable. The property `CheckPlpgsqlBodies` turns them off.
- Owners, privileges, default privileges and policies of row level security. A project declares the roles that it names (`RoleReference`), and what it does not say stays as it is in each database. The options `dropPrivilegesNotInSource`, `ignoreOwner` and `ignorePrivileges` change this.
- Renames that keep the data. `pgdt refactor rename` changes the scripts of a project and records the new name in a refactorlog; a deployment then renames schemas, tables, columns, constraints, indexes, sequences, types, their attributes and their values.
- `pgdt import`: creates a project from a database, and says what the project does not have. `pgdt update-project`: changes the scripts of a project to say what a database says, for all the differences or some of them, and leaves the other statements as they are.
- GitHub Actions: `setup-pgdt`, `build`, `report`, `script` and `publish`, with an identity of Microsoft Entra ID and no password if you want.
- Azure Pipelines tasks: `PgdtInstall`, `PgdtBuild`, `PgdtReport`, `PgdtScript` and `PgdtPublish`, with a service connection for PostgreSQL or an identity of Microsoft Entra ID.
- VS Code extension: problems, completion and rename in the scripts of a project, an explorer of what it has, templates, references and builds. A build writes the complete paths of scripts, and `-p:GenerateFullPaths=false` those from the project.
- In VS Code: connections, schema compare with a choice of the changes, publication after a report, scripts, import of a database, and help in publish profiles. `pgdt compare --with-scripts` writes how each object is defined on both sides.
- A tutorial, a guide to start from an existing database, answers to common questions, and samples: a small project, several schemas, pgvector. The documentation is also a site.
- Tests on the databases of 21 real applications, on each version of PostgreSQL: see [Compatibility](docs/user/compatibility.md).
- A release from one tag: packages, programs, extensions, SBOM, checksums and attestations, with a dry run.
- Visual Studio 2026 extension: creates, opens and builds database projects, with templates, property pages, references and errors that lead to their script. Its editor shows problems while you type, completes names, and has the definitions, references, renames and quick fixes of VS Code.
- In Visual Studio: connections, schema compare with a choice of the changes, publication after a report, scripts, and import of a database.
