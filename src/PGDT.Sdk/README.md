# PGDT.Sdk

Builds a PostgreSQL database project with `dotnet build` or MSBuild:

```xml
<Project Sdk="PGDT.Sdk/x.y.z">
  <PropertyGroup>
    <PostgresVersion>18</PostgresVersion>
  </PropertyGroup>
</Project>
```

Every `.sql` file of the folder describes the final state of the database. The build checks them without a server and produces a `.pgpac` file.

Building needs the .NET 11 runtime or a later one. Documentation: https://github.com/mgrosperrin/pgdt
