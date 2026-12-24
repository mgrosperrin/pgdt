# Getting started

This page creates a database project, builds it, and shows what the result has. No database is needed.

> PGDT is not published on nuget.org yet. Until then, [build the packages yourself](../agents/sdk-and-package.md#try-the-sdk).

## Before you start

Install the [.NET 11 SDK](https://dotnet.microsoft.com/download). Then install the templates:

```
dotnet new install PGDT.Templates
```

## Create a project

```
dotnet new pgdt-project -n Shop
cd Shop
```

The folder has a project file, `Shop.pgproj`:

```xml
<Project Sdk="PGDT.Sdk/0.1.0-dev">

  <PropertyGroup>
    <PostgresVersion>18</PostgresVersion>
  </PropertyGroup>

</Project>
```

`PostgresVersion` is the major version of your servers. To choose it when you create the project, add `--postgresVersion 17`.

## Add scripts

A project describes the database as it must be, not how to change it. Every `.sql` file of the folder belongs to the project, wherever it is. Add a schema:

```
dotnet new pgdt-schema -n sales -o schemas
```

This creates `schemas/sales.sql`:

```sql
CREATE SCHEMA sales;
```

You can also write the file yourself. `dotnet new list pgdt` shows all the templates.

## Build

```
dotnet build
```

PGDT reads the scripts and checks them. The result is a package, `bin/Debug/Shop.pgpac`. When something is wrong, the error says where:

```
schemas/sales.sql(3,1): error PGDT1013: DROP TABLE has no place in a script that describes the final state. Remove the CREATE statement of the object instead: the deployment finds what to drop.
```

Each code has [a page](diagnostics/index.md) that explains it.

## Look at the package

A `.pgpac` file is a zip file with your scripts and the description of the database, in JSON. Open it with any zip tool, or see [the package format](reference/package-format.md).

## Next

- [Write definition scripts](guides/writing-definition-scripts.md)
- [Use an extension](guides/extensions-and-catalogs.md)
- [All the settings of a project](reference/project-file.md)
- [Solve a build problem](guides/build-problems.md)
