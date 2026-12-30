# PostgreSQL Data Tools (PGDT)

[![CI](https://github.com/mgrosperrin/pgdt/actions/workflows/ci.yml/badge.svg)](https://github.com/mgrosperrin/pgdt/actions/workflows/ci.yml)

Describe a PostgreSQL database as a project of SQL scripts, validate it when you build, and deploy only the differences.

> **Status: ready for a first release.** Nothing is published yet. The table shows what works in this repository and what is planned.

## Why

Migration scripts say how a database changed, not what it should be. With PGDT the repository holds the desired structure of the database, written as plain `CREATE` statements. Building the project checks every reference without needing a database. PGDT then compares the result with a live database, generates the script that closes the gap, and applies it with safeguards against data loss.

## Features

| Feature | Status |
|---|---|
| Database project (`.pgproj`) checked at build time, producing a `.pgpac` package | schemas, extensions, types, collations, sequences, tables, partitions, indexes, extended statistics, views, functions, procedures, aggregates, triggers, event triggers, owners, privileges and policies; other objects are planned |
| Reading a live database into a package (`pgdt extract`) | schemas, extensions, types, collations, sequences, tables, partitions, indexes, extended statistics, views, functions, procedures, aggregates, triggers, event triggers, owners, privileges and policies |
| Comparison of a package with a live database (`pgdt compare`) | schemas, extensions, types, collations, sequences, tables, partitions, indexes, extended statistics, views, functions, procedures, aggregates, triggers, event triggers, owners, privileges and policies |
| Deployment script, report and publish (`pgdt script`, `pgdt report`, `pgdt publish`) | schemas, extensions, types, collations, sequences, tables, partitions, indexes, extended statistics, views, functions, procedures, aggregates, triggers, event triggers, owners, privileges and policies |
| Command line for people and for programs (`json`, `sarif`), as a .NET tool or one program without .NET | available |
| Deployment of a part of the differences | available |
| Packages shared through NuGet, for an application shell and its plugins | available |
| [Import of an existing database into a project](docs/user/guides/importing.md), and update of a project from a database | available |
| [Visual Studio 2026 extension](docs/user/ide/visual-studio.md) | available |
| [VS Code extension](docs/user/ide/vscode.md) | available |
| [GitHub Actions](docs/user/guides/ci-github-actions.md) | available |
| [Azure Pipelines tasks](docs/user/guides/ci-azure-pipelines.md) | available |

PostgreSQL 15 to 19 are supported. PGDT is tried on [the databases of 21 real applications](docs/user/compatibility.md), such as GitLab, Odoo and Nextcloud.

## Install

Nothing is published yet. This is what each release will have:

| To | Install |
|---|---|
| Create and build projects | `dotnet new install PGDT.Templates`, with the .NET 11 SDK. `PGDT.Sdk` comes with the project |
| Compare and deploy | `dotnet tool install --global PGDT.Tool`, or [a program without .NET](docs/user/guides/installing.md#without-net) |
| Edit in VS Code | The extension [PGDT](docs/user/ide/vscode.md), in the Marketplace and in Open VSX |
| Edit in Visual Studio 2026 | The extension [PGDT](docs/user/ide/visual-studio.md), in the Marketplace |
| Build and deploy with GitHub | [`mgrosperrin/pgdt/actions/...@v1`](docs/user/guides/ci-github-actions.md) |
| Build and deploy with Azure DevOps | The extension of the [Azure Pipelines tasks](docs/user/guides/ci-azure-pipelines.md) |

To try PGDT before, [build it](CONTRIBUTING.md).

## Roadmap

1. The first release.
2. [What projects cannot contain yet](docs/user/limitations.md#objects), such as operators, foreign tables and publications, and the syntax that is new in PostgreSQL 19.
3. Translations.

## Learn more

- [Getting started](docs/user/getting-started.md), in 15 minutes
- [User documentation](docs/user/index.md) and [samples](samples/README.md)
- [Implementation plan](docs/plan/00-overview.md) and [design decisions](docs/adr/)
- [Contributing](CONTRIBUTING.md) and [security policy](SECURITY.md)

## Acknowledgements and trademarks

PGDT is inspired by SQL Server Data Tools; it shares no code with it.

PostgreSQL is a trademark of the PostgreSQL Community Association of Canada. PGDT is an independent project, not affiliated with or endorsed by the PostgreSQL Community Association or the PostgreSQL Global Development Group.

Licensed under the [MIT license](LICENSE).
