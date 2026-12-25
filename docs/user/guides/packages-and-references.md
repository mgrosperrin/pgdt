# Share a package

A project can use the objects of another one, in the same database: a foreign key to its tables, a column with one of its types, a default value from its sequence. It references the other project, its `.pgpac` file, or a NuGet package that contains it.

| Reference | Use it when |
|---|---|
| `<ProjectReference Include="../Shell/Shell.pgproj" />` | Both projects are in the same repository |
| `<PackageReference Include="Contoso.Shell.Db" Version="[2.1,3.0)" />` | The other project has its own versions, on a NuGet feed |
| `<ArtifactReference Include="../packages/Audit.pgpac" />` | You only have the file |

## External or Merge

Each of them can have the attribute `Mode`:

| `Mode` | Who deploys the objects | Use it for |
|---|---|---|
| `External` (default) | Their own project | [A shell and its plugins](shell-and-plugins.md), which are released separately |
| `Merge` | This project, with its own objects | One package for a whole database |

With `External`, a deployment first checks that the target has what your project uses. If something is missing, it stops before any change ([PGDT4016](../diagnostics/PGDT4016.md)). It never changes nor drops the objects of the other project.

With `Merge`, this project also takes the [renames](renaming.md) that the other one recorded. It does not take its pre- and post-deployment scripts: add them to this project if you need them.

Only the objects that a referenced project defines itself are visible, not those that it takes from its own references. Reference these too.

## Make a NuGet package

```
dotnet pack Shell.pgproj --output ./packages
dotnet nuget push ./packages/Contoso.Shell.Db.2.1.0.nupkg --source https://nuget.contoso.com/v3/index.json
```

`msbuild -t:Pack`, from Visual Studio, does the same. The usual NuGet properties apply:

```xml
<PropertyGroup>
  <PackageId>Contoso.Shell.Db</PackageId>
  <PackageVersion>2.1.0</PackageVersion>
  <Authors>Contoso</Authors>
  <PackageLicenseExpression>MIT</PackageLicenseExpression>
  <PackageReadmeFile>README.md</PackageReadmeFile>
</PropertyGroup>
<ItemGroup>
  <None Include="README.md" Pack="true" PackagePath="/" />
</ItemGroup>
```

Without them, the id is the `PackageName` of the project, and the version is `1.0.0`. The projects and packages that the project references become dependencies of the NuGet package.

**A NuGet package contains your definition scripts**, with their comments, because the `.pgpac` file does. Do not publish what must stay private on a public feed.

A project that must not be packed says so with `<IsPackable>false</IsPackable>`.

## Use a NuGet package

Everything that NuGet does for a .NET project works here:

- Private feeds and their credentials, in `nuget.config`
- Version ranges. `[2.1,3.0)` accepts every version from 2.1, and not 3.0
- [Central package management](https://learn.microsoft.com/nuget/consume-packages/central-package-management), with `Directory.Packages.props`
- Lock files, with `RestorePackagesWithLockFile`

A NuGet package without a database package is left alone: a project can reference an ordinary one, such as a build tool.

A C# project can reference the NuGet package too, to publish its version with the application. It gets no assembly from it.

## When a new version breaks something

A build finds it: update the version of the reference, and build. A column that is gone gives an error on the line that uses it.

Whoever publishes the package can look before the release:

```
pgdt compare --source new.pgpac --target previous.pgpac
```

In the build of the package, compare with the last version that you released. Look at what is "only in the target" and at the types that change: this is what can break the projects of others.

## Without NuGet

If your build cannot use a NuGet feed, download the `.pgpac` file with your own tools, and use `ArtifactReference`. You lose the version ranges, the restore and the update tools of NuGet. A `.nupkg` file is a zip file: the package is in its folder `pgpac`.
