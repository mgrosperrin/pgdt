# The Visual Studio extension

`extensions/visualstudio/`: an extension that runs inside Visual Studio 2026 ([ADR 0023](../adr/0023-visual-studio-uses-the-common-project-system.md)). Visual Studio brings the project system (CPS), the .NET part of it and a client for language servers; we say what our projects have, and bring the server.

| Path | |
|---|---|
| `src/PGDT.Sdk/Sdk/VisualStudio/` | What a project says to Visual Studio: capabilities, kinds of files, property pages, properties of references |
| `src/PGDT.Templates/VisualStudioGenerator.cs` | Makes the templates from the [catalog](sdk-and-package.md#templates) |
| `PGDT.VisualStudio/ProjectType.pkgdef` | The project type. Its GUID is `DefaultProjectTypeGuid` of PGDT.Sdk |
| `PGDT.VisualStudio/ProjectSystem/` | Components for the capability `PGDT`: the editor of scripts, the property pages, the icons, the node **Database References** |
| `PGDT.VisualStudio/Templates/NameWizard.cs` | Gives the name of a new file to its template, as an SQL identifier |
| `PGDT.VisualStudio/Editor/` | The client of the [language server](language-server.md), and the colors of scripts |
| `PGDT.VisualStudio/Commands.vsct` | The menu **Tools**, **PostgreSQL Data Tools** |
| `PGDT.VisualStudio.IntegrationTests/` | Drives the experimental instance from outside |

It targets .NET Framework 4.7.2 and its `.vsix` builds on Windows only, so it has its own solution, `PGDT.VisualStudio.slnx`, and `PGDT.slnx` does not have it. On Linux, `dotnet build -t:Compile` in a project folder checks the C#, but not `Commands.vsct`. `tests/PGDT.VisualStudio.Tests` compiles the files that do not need Visual Studio and tests them everywhere.

## Try it

The **experimental instance** is a second Visual Studio on the same machine, with its own extensions and settings. Nothing here touches the normal one. You need the workload **Visual Studio extension development**.

```
eng/build.ps1 local-feed                   # PGDT.Sdk and the templates
extensions/visualstudio/deploy.ps1         # builds the extension and installs it in the experimental instance
extensions/visualstudio/test.ps1           # the same, then the integration tests
```

`deploy.ps1` writes the command that starts the instance. A project needs a `nuget.config` that knows `artifacts/local-feed` ([how](sdk-and-package.md#try-the-sdk)).

- Close the experimental instance before you deploy.
- The `.vsix` has the language server and `pgdt`, for x64 and arm64. `deploy.ps1` only builds those of your processor, with `eng/build.sh dist`, and `-NoPrograms` keeps those of the last time. A release build fails when one is missing.
- `dotnet build` makes the `.vsix`, but only `MSBuild.exe` of Visual Studio installs it. `deploy.ps1` finds it.
- **`VSSDK1031`**: MSBuild copied the extension and the instance does not see it. `deploy.ps1` then uses the installer of Visual Studio.
- **"Unsupported" projects**: Visual Studio has an old list of its extensions, for example after somebody deleted a folder in `%LOCALAPPDATA%\Microsoft\VisualStudio\18.0_*Exp\Extensions`. Write an empty file `extensions.configurationchanged` in that folder, and deploy again.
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

## The editor

| File of `Editor/` | Role |
|---|---|
| `OpenProjects` | The open database projects, from the project system. It decides which scripts are ours: those in the folder of a project, and its links |
| `ScriptContentType`, `OpenScripts` | Give the content type `pgdt-sql` to those scripts, and to no other `.sql` file: when Visual Studio opens one, and when a project opens or closes around it |
| `LanguageServer` | Gives the server to Visual Studio, which starts it with the first script and stops it with the solution. Tells it the projects and the language of Visual Studio, and starts it again after a crash, 5 times at most |
| `ServerMessages`, `ServerText` | Look at some messages between Visual Studio and the server |
| `PackageScripts` | Copies of the scripts of Packages, to read |
| `Grammar`, `LineStates`, `ScriptClassifier` | The colors |
| `ServerOptions` | The page of **Tools**, **Options** |

**The content type is the switch.** Visual Studio gives the features of a language server to the content types that its client names. Ours is only for scripts of open projects, so the SQL Server editor and other extensions keep theirs.

**SQL Server Data Tools has an editor for all `.sql` files**, and on arm64 it does not even start. `ScriptEditor` (`ProjectSystem/`) gives the text editor to the scripts of our projects. A file that is in no project does not have this choice: open one with its editor (`OpenDocumentWithSpecificEditor`), or give it another extension, as `PackageScripts` does. A test opens a script from its project, never by its path.

**Projects and language go in `initializationOptions`.** Visual Studio opens a solution and not a folder, and does not send its language, so the client gives `folders` and `locale` there. The server takes them before those of the protocol. Each folder is a `.pgproj` file, which the server accepts too: a folder could have projects that are not in the solution.

**`ServerMessages` repairs what Visual Studio does not do:**

- After a build, the Error List would have each error twice. A filter hides those of the build in the files that the server follows, or the one of the build would stay when a person repairs the script. When the server stops, the ones of the build come back. After a fall, Visual Studio keeps the errors of the server for ever, so the same filter hides what a server that stopped has said (`ForgetErrorsAsync`).
- The server reads the project file and the refactorlog from the disk. A rename that changes one of them is refused while it has changes that nobody saved.
- Visual Studio opens files only, and a script of a Package is in no file. A definition that is in a Package leads to a copy that cannot be changed, in the temporary folder.

**The colors come from the grammar of VS Code** (`extensions/vscode`), which the build embeds. Visual Studio reads TextMate grammars for files that have no content type of their own, so ours are not in this case: `Grammar` interprets the few constructs that this grammar uses, and gives the scopes to the standard classifications of Visual Studio. The themes, high contrast too, then have their colors. A new construct in the grammar needs its support in `Grammar`, and the tests say so. Brackets and folding come from `language-configuration.json`, through `ProjectType.pkgdef`. Visual Studio takes the comments of this file for languages with a TextMate grammar only, so `CommentCommands` has them.

Text goes in `Texts.resx`, and never in the code: a unit test fails for a text that is missing or that nothing uses. `Commands.vsct` has the texts of the commands, and `VSPackage.resx` those of the options pages.

To read what the server and Visual Studio say to each other, choose **Everything the server does** in the options.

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
| The grammar, the colors of lines | `PGDT.VisualStudio.Tests`, everywhere |
| Files, every template, builds, errors, references, the editor | `test.ps1`: about 5 minutes, on a machine with Visual Studio, which nobody uses meanwhile: one test types with the keyboard |
| What only an eye can judge | [The manual checklist](visual-studio-manual-test.md), before a release |

The integration tests use the automation model (DTE) and not the test library of Microsoft: that one needs an unlocked session, puts an extension of its own in the instance, and hides types of CPS from the test. They close the start window and the news of Visual Studio, type with the keyboard, and say on failure what the screen, the Output window and the log had. When Visual Studio does not answer any more, `stacks.cs` shows what its threads do: it happened once in ten runs on arm64, while a script opened from a template, and nobody knows why yet. **A command that is available can still show an error to a person**: read the screen when you add a page or a dialog.

**In CI**, `.github/workflows/visual-studio.yml` runs them on the machines of GitHub that have Visual Studio 2026, x64 and arm64, when a pull request changes what they test. It also installs the `.vsix` in the normal instance, as a person does. Its artifacts have the `.vsix` and pictures of the screen: `error.png`, `completion.png`, and `failed-<test>.png` when a test fails. Look at them before you ask a person to try.

The format check does not run there: run `dotnet format extensions/visualstudio/PGDT.VisualStudio.slnx` yourself.

## Known gaps

Found by reading the code when step 26 was reviewed, not in Visual Studio. Try each one there, then correct it or remove it from this list.

- **Suppressed warnings** of the page Database shows the evaluated `NoWarn`, to which `Sdk.targets` adds `NU5128`. Editing the box can write that code in the project file.
- **Delete** is available for a reference that an imported file declares, such as `Directory.Build.props`, and does nothing: `ReferencesTree.CanRemove` does not look at it.
- Visual Studio can add a number to the default name of a new file. For the template of an extension, the script would then create `pg_trgm1`, which does not exist.
- The project embeds every `VSPackage*.resx` with `WithCulture="false"`. A translation, `VSPackage.<language>.resx`, would not become a satellite assembly.
- There is no dialog to add an extension, a role or a `.pgpac` file as a reference: a person edits the project file.
- The publisher in `source.extension.vsixmanifest` is a name to show. The account of the Marketplace is `mgrosperrin`, as for the other extensions.
