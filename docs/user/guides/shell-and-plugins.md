# A shell and its plugins

An application can have a core, the *shell*, and plugins that other teams release at their own pace. All share one database. Each part has its own database project:

- the **shell** creates the schema `shell`, and publishes its package on a NuGet feed
- each **plugin** references this package, creates its own schema, and links to the tables of the shell

The folder [`samples/shell-and-plugins`](https://github.com/mgrosperrin/pgdt/tree/main/samples/shell-and-plugins) has a complete example.

## The shell

```xml
<Project Sdk="PGDT.Sdk/0.1.0-dev">
  <PropertyGroup>
    <PackageId>Contoso.Shell.Db</PackageId>
    <PackageVersion>2.1.0</PackageVersion>
  </PropertyGroup>
</Project>
```

```sql
CREATE SCHEMA shell;
CREATE TABLE shell.users (id integer PRIMARY KEY, name text NOT NULL);
```

[Pack it and push it](packages-and-references.md#make-a-nuget-package) to your feed. Every object of the shell is visible to the plugins: say in its README which ones you will keep.

## A plugin

```xml
<ItemGroup>
  <PackageReference Include="Contoso.Shell.Db" Version="[2.1,3.0)" />
</ItemGroup>
```

```sql
CREATE SCHEMA billing;
CREATE TABLE billing.invoices (
    id    integer PRIMARY KEY,
    owner integer REFERENCES shell.users
);
```

The build checks every name against the package of the shell. You need no database.

**Each schema has one owner.** A plugin cannot create something in the schema `shell` ([PGDT3019](../diagnostics/PGDT3019.md)), nor change a table of the shell ([PGDT3010](../diagnostics/PGDT3010.md)). If a plugin needs an index on `shell.users`, ask for it in the shell. The schema `public` belongs to nobody, unless a project creates it: avoid it.

**An extension belongs to the whole database.** Declare it in the shell: the plugins then see its types and functions. If two projects declare the same extension, they must put it in the same schema: PGDT does not move an extension while the database has objects of others ([PGDT4019](../diagnostics/PGDT4019.md)).

## Deploy

Deploy the shell first, then the plugins in any order:

```
pgdt publish --source Shell.pgpac --target ...
pgdt publish --source Billing.pgpac --target ...
```

Before it changes anything, PGDT checks that the database has what the plugin uses:

| The database | Result |
|---|---|
| does not have an object that the plugin uses | The deployment stops ([PGDT4016](../diagnostics/PGDT4016.md)) |
| has it with another type, for example | A warning ([PGDT4017](../diagnostics/PGDT4017.md)). For a type, everything that it is made of counts |
| has another version of the shell, but what the plugin uses is the same | Nothing to say |

A deployment of the plugin never changes nor drops what the shell provides.

To update the shell, look first at what the new version removes. PostgreSQL refuses to drop a table that a foreign key of a plugin uses, and the deployment of the shell is then cancelled. Release a version of the plugins without it before.

## Extensions

A database has an extension only once, with one version and in one schema. Declare it in the shell only. If two projects declare it, they must agree:

- on the schema: PGDT refuses to move an extension while the database has objects of another project ([PGDT4019](../diagnostics/PGDT4019.md));
- on the version: the deployment that asks for another version updates the extension for everybody, and PostgreSQL rarely has a way back. The other project then stops with [PGDT4010](../diagnostics/PGDT4010.md), until it asks for the same version. Leave `VERSION` out unless you need one: any version is then right.

## Remove what is no longer in a project

By default, PGDT keeps the objects that only the database has. The option `dropObjectsNotInSource` drops them, and must then know which schemas belong to the plugin ([PGDT4018](../diagnostics/PGDT4018.md)):

```json
{
  "dropObjectsNotInSource": true,
  "includeSchemas": [ "billing" ]
}
```

The shell needs this option too. It references nobody, so PGDT cannot know that it shares its database, and it would drop the plugins without a word. The same is true of a project that merges everything. The [data](deploying.md) is still protected, but not empty tables.

## Remove a plugin

Deploy a project without any script, with the schemas of the plugin. PGDT asks you to accept the loss of its data:

```
pgdt publish --source Nothing.pgpac --target ... --drop-objects-not-in-source --include-schemas billing --block-on-possible-data-loss=false
```

Look at `pgdt report` with the same options before.

## Deploy everything at once

For a new installation or for tests, a project can merge all the packages. It needs no script:

```xml
<ItemGroup>
  <PackageReference Include="Contoso.Shell.Db" Version="2.1.0" Mode="Merge" />
  <PackageReference Include="Contoso.Billing.Db" Version="1.4.0" Mode="Merge" />
</ItemGroup>
```

Its package has the shell and the plugins, in the right order. A plugin can still be deployed alone later.
