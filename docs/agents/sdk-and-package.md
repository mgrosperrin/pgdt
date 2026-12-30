# Package, references and SDK

## The package

`src/PGDT.Package` reads and writes `.pgpac` files. The public description is `docs/user/reference/package-format.md`, with JSON schemas in `docs/schemas/`; `PackageTests` validates a package that has every member against them. **When you add a member to the JSON of the Model or of the Package, add it to the schema**: the test fails if the package of the test has it. Add it there too (`PackageTests.Everything`).

- `PackageWriter.Write` gives the same bytes for the same content: sorted entries, the date 1980-01-01, the platform byte erased. Compressed bytes depend on the version of .NET and on the processor, so compare `hashes` across machines, not files.
- `PackageReader` reads the manifest first, and refuses a greater `formatVersion` before it looks at the rest. Everything that is wrong in the bytes becomes an `InvalidPackageException` with a Message. Unknown members are ignored.
- Change `PackageManifest.CurrentFormatVersion` only when an older reader would be wrong (rule C6).
- Paths never leave the package: `..` becomes `_parent`. When two files would have the same place, the second one gets a number.
- `PackageReader` trusts nothing: it checks the hash and the size of each entry, and refuses a path that could leave the folder where someone extracts it.
- Merged packages can share an element that is the same in both. What an extension brings (`ImpliedBy`: its schema, extensions) loses its source when a project merges it: the project creates it, which lets a project or another package, `External` too, define it (`ReferencedPackages`). `CASCADE` does not make two copies of an extension different. In a package that such a project makes, it is a definition like any other.
- The SDK writes the path of its compiler in `obj/**/*.compiler.cache`, an input of the build: another version of the SDK compiles again.
- NJsonSchema, used by the tests, ignores `const`: write `"enum": [1]`.

## References

`ReferenceLoader` turns the references of the build manifest into `ReferencedExtension` and `ReferencedPackage`. `ReferencedPackages` gives their elements to the compiler.

- Only the elements that a package defines itself are visible, not those that it takes from others (ADR 0011). A project that merges a package must therefore reference what this package needs (PGDT3012).
- During a compilation, every part of a referenced element has a `Provider`. The Assembler takes it as it is; no resolver, validator or implicit source runs on it, because its own project did that with its own search path. Its dependencies come from its Model.
- `External`: the `Provider` stays, so `Element.IsDeployed` is false. Nothing can define, complete or extend the element (PGDT3008, PGDT3010).
- `Merge`: the `Provider` is removed from the result. A script can comment on the element or add a child, such as a trigger. The resolvers run on the new child, **but not on a property that a statement adds to an existing part**. If a kind reads a statement that adds a reference to an object, such as `ALTER SEQUENCE ... OWNED BY`, resolve it in the binder or extend `ResolvedElements`.
- The pre- and post-deployment scripts of a merged package are not merged: their order with those of the project would be a guess. Its refactorlog is, because the project now deploys its tables (`ReferenceLoader.Refactorlogs`).
- The schemas of an `External` package have one owner: `SchemaMembership` reports an element of the project in one of them (PGDT3019). A new kind has nothing to do for that.
- `references.json` also has the packages that a referenced package needs, with `requiredBy`. Nothing resolves against them.
- What a deployment checks is in [deployment.md](deployment.md#references).
- An extension that a referenced package needs is loaded when PGDT has its pack; otherwise PGDT3015 says that names are not all checked.

## The SDK

`src/PGDT.Sdk` is a NuGet package without code of its own. Its build puts it in `artifacts/local-feed`:

| Path in the package | Holds |
|---|---|
| `Sdk/Sdk.props`, `Sdk/Sdk.targets` | What MSBuild imports before and after the project file |
| `Sdk/VisualStudio/` | What only Visual Studio reads ([visual-studio-extension.md](visual-studio-extension.md)) |
| `tools/tasks/` | `PGDT.Build.dll`, for the MSBuild of `dotnet` and the one of Visual Studio (netstandard2.0) |
| `tools/compiler/` | The published `PGDT.Cli`, with the parser of every supported platform |

**A `.pgproj` is a project of `Microsoft.NET.Sdk` whose `CoreCompile` target runs PGDT.** Restore, `ProjectReference`, solutions, `Clean`, up-to-date checks and copies come from there. Consequences:

- It needs a `TargetFramework`: `netstandard2.0`, without its reference assemblies, so nothing is downloaded. Users never see it, except in the file `obj/project.assets.json`.
- Settings that only make sense for an assembly are turned off **after** the import of `Sdk.props`, because a `Directory.Build.props` file, which is often about C#, would win otherwise. Defaults that a repository can choose have a condition.
- The common targets reset the metadata of `ProjectReference` that they know: ours is set after their import.

`PgdtWriteBuildManifest` writes `obj/<configuration>/<project>.build.json` ([the build manifest](compiler.md#the-build-manifest)) only when its content changes. It is an input of `CoreCompile`, so a new, removed or excluded file, a property or a reference starts a compilation, whatever the dates of the files. An editor runs this target alone, with `-p:DesignTimeBuild=true;BuildProjectReferences=false`, to know what a project has.

The target `PgdtResolveReferences` returns the packages that a project references, as `PgdtPackage` items: the path, `Mode`, `From` (`project`, `nuget` or `file`) and, from NuGet, `NuGetPackageId`. An editor calls it like the previous one, after a restore.

**To add a way to reference a package**, add a target to `PgdtResolveReferencesDependsOn` that creates `PgdtPackage` items: a path, with the metadata `Mode`.

`PGDT.Build` never loads the compiler (ADR 0007). It starts `dotnet exec PGDT.Cli.dll compile` with the `dotnet` of `DOTNET_HOST_PATH`, then the one of the .NET SDK that Visual Studio uses, then the one of the `PATH`. The compiler prints lines that MSBuild reads. The few errors of the tasks themselves are in `BuildStrings.resx`, with their code at the start: MSBuild separates them. `WriteBuildManifest` writes JSON itself: in MSBuild, another version of a library can already be loaded.

### NuGet packages

`dotnet pack` gives `pgpac/<PackageId>.pgpac` and `build/<PackageId>.props`, a copy of `Sdk/PackageContent.props`, which finds the id in its own name. [ADR 0011](../adr/0011-packages-are-shared-as-nuget-packages.md) says why this form.

- NuGet imports this `.props` file only for direct references. It adds a `PgdtNuGetFile` item. The task `FindReferencedPackages` joins it with the `PackageReference` of the same id, whatever its case, to take its `Mode`. Never give `PackageReference` a default `Mode` in `Sdk.props`: the task reports a package without a `.pgpac` only when someone wrote one (PGDT0025).
- A package without a `.pgpac` file, such as an MSBuild extension, is left alone.
- NuGet does not make a dependency of a `ProjectReference` with `ReferenceOutputAssembly="false"`, so ours does not have it. A database project gives no assembly anyway.
- `DeterministicTimestamp` needs a date. `true` has no effect, and no message says so.
- `NuGetTests` does all this with the real tools. The test with the MSBuild of Visual Studio only runs on Windows. Another test builds `samples/shell-and-plugins`.

### Try the SDK

1. Run `eng/build.sh local-feed` (or `eng/build.ps1 local-feed`). Repeat it after each change: NuGet would otherwise keep using the copy that it extracted before.
2. In the folder of the project to build, outside this repository, create `nuget.config`:

   ```xml
   <configuration>
     <packageSources>
       <add key="pgdt" value="/path/to/pgdt/artifacts/local-feed" />
     </packageSources>
   </configuration>
   ```

3. Run `dotnet new install /path/to/pgdt/artifacts/local-feed/PGDT.Templates.<version>.nupkg`, then `dotnet new pgdt-project -n Shop` and `dotnet build Shop`.

If a change has no effect, an MSBuild process still has the previous version: `dotnet build-server shutdown`, or set `MSBUILDDISABLENODEREUSE=1`. The tests do this, and use a NuGet cache of their own.

## Templates

A folder of `src/PGDT.Templates/templates` is a template, and its name is the id: `schema` gives `dotnet new pgdt-schema`. It is the only source, also for the IDEs (steps 24 and 26).

| File | Holds |
|---|---|
| `template.json` | Name, description, kind, default name and parameters ([schema](../schemas/template.schema.json)). `kind` is a kind of element, `project` or `refactorlog` |
| `content.sql` | The script, which gets the name that the user chooses. A template with several files has a folder `content` instead |
| `template.<culture>.json` | Translations: `name`, `description`, and `parameters` by name. None is shipped yet |

Placeholders, in files and in their names: `{{name}}`, `{{parameter}}`, and `{{parameter:identifier}}` for an SQL identifier, quoted when it has capitals, spaces or punctuation. `{{sdkVersion}}` is the version of the package.

`DotNetNewGenerator` writes the `dotnet new` form, and `VisualStudioGenerator` the one of [Visual Studio](visual-studio-extension.md#templates). Snapshots check both. `TemplateTests` checks every folder and builds a project from the templates: **add the new template there**.
