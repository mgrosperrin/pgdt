# Build problems

An error that starts with `PGDT` has [a page](../diagnostics/index.md) with its reasons and what to do. This page is about the others.

## The SDK 'PGDT.Sdk/...' specified could not be found

MSBuild gets the SDK from NuGet. Check that:

- The project file has a version: `<Project Sdk="PGDT.Sdk/x.y.z">`. A `global.json` file can have it instead, under `msbuild-sdks`.
- This version exists in one of the sources of your `nuget.config`. When it maps packages to sources, `PGDT.*` needs a line.

## The .NET runtime is missing

[PGDT0007](../diagnostics/PGDT0007.md): the compiler needs the .NET 11 runtime or a later one, whatever the version of the SDK that runs the build. On a build server, add it to the step that installs .NET.

## A script is not checked, or should not be

Every `.sql` file under the folder of the project is a definition script. To see the list:

```
dotnet build -getItem:Build
```

To leave a folder out, set `<DefaultItemExcludes>$(DefaultItemExcludes);drafts/**</DefaultItemExcludes>`. A script that inserts data belongs to `PostDeploy`. When a project is in a folder of another one, leave its folder out too.

## A change has no effect

A build compares the dates of files. `dotnet build -t:Rebuild` compiles in any case. A warning is only shown when PGDT compiles, so a second build does not repeat it.

## See everything that the build does

`dotnet build -bl` writes `msbuild.binlog`, which the [MSBuild log viewer](https://msbuildlog.com) opens. It contains the paths and the environment variables of your machine: look at it before you share it. The file `obj/<configuration>/<project>.build.json` is what the compiler receives.
