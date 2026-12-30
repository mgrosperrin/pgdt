# The Visual Studio extension

`extensions/visualstudio/`: an extension that runs inside Visual Studio 2026 ([ADR 0023](../adr/0023-visual-studio-uses-the-common-project-system.md)). Visual Studio brings the project system (CPS) and the .NET part of it; we say what our projects have.

| Path | |
|---|---|
| `src/PGDT.Sdk/Sdk/VisualStudio/` | What a project says to Visual Studio: capabilities, kinds of files, property pages, properties of references |
| `src/PGDT.Templates/VisualStudioGenerator.cs` | Makes the templates from the [catalog](sdk-and-package.md#templates) |
| `PGDT.VisualStudio/ProjectType.pkgdef` | The project type. Its GUID is `DefaultProjectTypeGuid` of PGDT.Sdk |
| `PGDT.VisualStudio/ProjectSystem/` | Components for the capability `PGDT`: the editor of scripts, the property pages, the icons, the node **Database References** |
| `PGDT.VisualStudio/Templates/NameWizard.cs` | Gives the name of a new file to its template, as an SQL identifier |
| `PGDT.VisualStudio.IntegrationTests/` | Drives the experimental instance from outside |

It targets .NET Framework 4.7.2 and builds on Windows only, so it has its own solution, `PGDT.VisualStudio.slnx`, and `PGDT.slnx` does not have it.

## Try it

The **experimental instance** is a second Visual Studio on the same machine, with its own extensions and settings. Nothing here touches the normal one. You need the workload **Visual Studio extension development**.

```
eng/build.ps1 local-feed                   # PGDT.Sdk and the templates
extensions/visualstudio/deploy.ps1         # builds the extension and installs it in the experimental instance
extensions/visualstudio/test.ps1           # the same, then the integration tests
```

`deploy.ps1` writes the command that starts the instance. A project needs a `nuget.config` that knows `artifacts/local-feed` ([how](sdk-and-package.md#try-the-sdk)).

- Close the experimental instance before you deploy.
- `dotnet build` makes the `.vsix`, but only `MSBuild.exe` of Visual Studio installs it. `deploy.ps1` finds it.
- **`VSSDK1031`, or "unsupported" projects**: Visual Studio has an old list of its extensions, for example after somebody deleted a folder in `%LOCALAPPDATA%\Microsoft\VisualStudio\18.0_*Exp\Extensions`. Write an empty file `extensions.configurationchanged` in that folder, and deploy again.
- After a change in `Sdk/VisualStudio`, run `local-feed` again and restart the instance.

To find a problem: start the instance with `/log <file>`, and look for `CPS` in the file. The project system writes its failures in `%TEMP%\VsProjectFault_*.failure.txt`.

## How a project builds

Visual Studio runs `PGDT.Sdk` in its own `MSBuild.exe`, on .NET Framework, with `BuildingInsideVisualStudio=true`. The tasks of the SDK start the compiler in another process, on .NET (ADR 0007), so both have the same result. `SdkTests` checks this with the MSBuild of Visual Studio.

`Sdk.targets` imports `PGDT.VisualStudio.targets` only with that property, and only when Visual Studio has the .NET project system. The command line never reads it.

## Rules of the project system

- **A rule that extends another one** (`OverrideMode="Extend"`) goes only in the contexts where the other one is. Elsewhere it has no source of data, and the project opens with limited functionality.
- **Remove a .NET page with those that use its properties.** The page Package reads a property of Application.
- **`ReferencesTree` changes its last tree**, and does not make another one: nodes keep their selection and what is expanded.
- **The automation model writes a star** before nodes that are not files: `*Dependencies`.
- The public CPS package is older than Visual Studio. Use few of its types, and only public ones.

## Templates

The build of the extension runs `PGDT.Templates`, which writes `.vstemplate` files in `artifacts/obj` and adds their texts to `VSPackage.resx`. A snapshot of `TemplateTests` has all of them.

- A new kind needs its group in `VisualStudioGenerator.GroupOfKind`, and its icon: add it to `src/PGDT.Templates/icons/draw.ps1` and run that script.
- `<Icon Package="…" ID="…">` takes a resource of a package, and not an image of the image catalog (`KnownMonikers`). With one of those, the dialogs show their default icon, without an error.
- When **Add New Item** shows the names of folders (`Functions`) and not those of groups (`Functions and Procedures`), Visual Studio could not read the `.vstman` file of the extension. Start it with `/log`, and look for `vstman` in the log.
- The dialogs of Visual Studio only ask for a name, so parameters have their default values.
- A template with a second `$name$` of Visual Studio in its script would lose it. `$$` is safe.

## Tests

| What | Where |
|---|---|
| The templates, the quotes of names | `TemplateTests`, everywhere |
| What a project says to Visual Studio | `SdkTests`, when Visual Studio is there |
| Files, every template, builds, errors, references | `test.ps1`: about 3 minutes, on a machine with Visual Studio. Also when the Windows session is locked |
| What only an eye can judge | [The manual checklist](visual-studio-manual-test.md), before a release |

The integration tests use the automation model (DTE) and not the test library of Microsoft: that one needs an unlocked session, puts an extension of its own in the instance, and hides types of CPS from the test. **A command that is available can still show an error to a person**: read the screen when you add a page or a dialog.

They do not run in CI, and neither does the format check: run `dotnet format extensions/visualstudio/PGDT.VisualStudio.slnx` yourself.

## Known gaps

Found by reading the code when step 26 was reviewed, not in Visual Studio. Try each one there, then correct it or remove it from this list.

- **Suppressed warnings** of the page Database shows the evaluated `NoWarn`, to which `Sdk.targets` adds `NU5128`. Editing the box can write that code in the project file.
- **Delete** is available for a reference that an imported file declares, such as `Directory.Build.props`, and does nothing: `ReferencesTree.CanRemove` does not look at it.
- Visual Studio can add a number to the default name of a new file. For the template of an extension, the script would then create `pg_trgm1`, which does not exist.
- The project embeds every `VSPackage*.resx` with `WithCulture="false"`. A translation, `VSPackage.<language>.resx`, would not become a satellite assembly.
- There is no dialog to add an extension, a role or a `.pgpac` file as a reference: a person edits the project file.
- The publisher in `source.extension.vsixmanifest` is a name to show. The account of the Marketplace is `mgrosperrin`, as for the other extensions.
