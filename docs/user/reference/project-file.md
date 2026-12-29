# Project file

A database project is a `.pgproj` file, built by MSBuild with the SDK `PGDT.Sdk`:

```xml
<Project Sdk="PGDT.Sdk/0.1.0-dev">
  <PropertyGroup>
    <PostgresVersion>18</PostgresVersion>
    <SearchPath>shop;public</SearchPath>
  </PropertyGroup>
  <ItemGroup>
    <ExtensionReference Include="pg_trgm" />
    <RoleReference Include="shop_reader" />
    <PostDeploy Include="deployment/reference-data.sql" />
  </ItemGroup>
</Project>
```

`dotnet build`, `dotnet clean`, solutions and `Directory.Build.props` files work as with any .NET project.

`dotnet sln add` puts a project in a solution. If you write the `.slnx` file yourself, the project needs its type:

```xml
<Project Path="Shop/Shop.pgproj" Type="76a8f216-c60f-4b48-8e10-d46ee49d5a1c" />
```

## Properties

| Property | Default | Meaning |
|---|---|---|
| `PostgresVersion` | `18` | The major version of the servers to deploy to, from 15 to 19 |
| `SearchPath` | `$(DefaultSchema)` | The schemas where PGDT looks for a name without a schema, in order. Separate them with `;` or `,` |
| `DefaultSchema` | `public` | The value of `SearchPath` when you do not set it |
| `PackageName` | the name of the project file | The name of the package, and of its file |
| `PackageVersion` | `$(Version)`, which is `1.0.0` | The version of the package |
| `CheckPlpgsqlBodies` | `true` | `false`: no warning about the tables, columns and functions in the [bodies in `plpgsql`](../guides/function-bodies.md). PGDT still checks their syntax |
| `TreatWarningsAsErrors` | `false` | `true` turns every warning into an error |
| `WarningsAsErrors` | | The codes of the warnings to turn into errors, such as `PGDT1012;PGDT2008` |
| `NoWarn` | | The codes of the warnings to hide. An error cannot be hidden |
| `EnableDefaultItems` | `true` | `false`: the project only has the files that it lists |
| `DefaultItemExcludes` | `bin` and `obj` | What the default items leave out. Add to it: `$(DefaultItemExcludes);drafts/**` |
| `OutputPath` | `bin/$(Configuration)/` | Where the package goes |
| `PgdtDotNetHost` | the `dotnet` program that runs the build | The path of the `dotnet` program that runs the compiler. It needs the .NET 11 runtime or a later one |

## Items

| Item | Default | Meaning |
|---|---|---|
| `Build` | `**/*.sql` | The [definition scripts](../guides/writing-definition-scripts.md). Their order does not count |
| `PreDeploy` | | Scripts to run before each deployment, in the order of the project file. They are not definition scripts |
| `PostDeploy` | | Scripts to run after each deployment, in the same way |
| `Refactorlog` | `**/*.refactorlog.json` | The [renamed objects](refactorlog.md) |
| `ExtensionReference` | | An extension of PostgreSQL that the project uses |
| `RoleReference` | | A role that the scripts name. See [Roles](#roles) |
| `ProjectReference` | | Another database project. It is built first |
| `PackageReference` | | A NuGet package that contains a `.pgpac` file |
| `ArtifactReference` | | A `.pgpac` file |

A file outside the folder of the project can be an item too: `<Build Include="../common/audit.sql" />`.

### Extensions

```xml
<ExtensionReference Include="pg_trgm" />
<ExtensionReference Include="hstore" Version="1.8" />
<ExtensionReference Include="postgis" Pack="packs/postgis.json" />
```

`Version` is checked against what PGDT knows. `Pack` is the path of a catalog pack, for an extension that PGDT does not have. See [extensions and catalogs](../guides/extensions-and-catalogs.md).

### Roles

```xml
<RoleReference Include="app_owner;app_reader" />
```

A role belongs to the server, so no script creates it. The project declares each role that its scripts name, as an owner, in a `GRANT` or in a policy ([PGDT2072](../diagnostics/PGDT2072.md)). Write the name as PostgreSQL has it, without quotes: `Sales Team`. The roles whose names start with `pg_`, and `PUBLIC`, need no declaration. See [Owners, privileges and policies](../objects/security.md#roles).

### Other projects and packages

```xml
<ProjectReference Include="../Shell/Shell.pgproj" />
<PackageReference Include="Contoso.Shell.Db" Version="[2.1,3.0)" />
<ArtifactReference Include="../packages/Audit.pgpac" Mode="Merge" />
```

| `Mode` | Meaning |
|---|---|
| `External` (default) | The scripts can use the objects of the other project. This project does not deploy them: the other one does, in the same database |
| `Merge` | The objects join this project, and are deployed with it |

Only the objects that the other project defines are visible, not those that it takes from its own references: reference these too. The deployment scripts of a merged package are not merged, but its [renames](refactorlog.md) are. The guide [Share a package](../guides/packages-and-references.md) says which reference to choose.

With `External`, the project cannot create an object in a schema of the other project ([PGDT3019](../diagnostics/PGDT3019.md)).

Merged packages can have an object in common when it is exactly the same one, because each of them merged a third package. What an extension brings (its schema, or other extensions with `CASCADE`) can also be in several of them, in an `External` package or in the project. When nothing else provides it, the project creates it itself, before what needs it.

A C# project can reference a database project, to build it first. It gets no assembly from it.

### NuGet packages

`dotnet pack` puts the `.pgpac` file in a NuGet package. The usual properties apply, such as `PackageId`, `PackageVersion`, `Authors` and `PackageReadmeFile`. See [make a NuGet package](../guides/packages-and-references.md#make-a-nuget-package).

## Files that a build writes

| File | What it is |
|---|---|
| `bin/<configuration>/<PackageName>.pgpac` | The [package](package-format.md) |
| `obj/` | Working files. Do not commit them |

A build only compiles when something changed: a script, the list of files, a property or a reference.
