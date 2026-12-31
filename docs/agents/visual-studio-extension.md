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
| `PGDT.VisualStudio/Database/` | What comparing, publishing and importing do, without Visual Studio |
| `PGDT.VisualStudio/Windows/` | The windows that show it |
| `PGDT.VisualStudio/Commands.vsct` | The commands: **Tools**, **PostgreSQL Data Tools**, the menus of projects and files, and **File**, **New** |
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
| `ScriptFolds` | The parts of a script that fold |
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
- Visual Studio folds a script with what the server says, but its code compares the old text and the new one when an open script changes on the disk, as after **Update the Project**. That fails, and a person sees an error. So Visual Studio gets no folds, and `ScriptFolds` has the answers of the server and shows them. Its spans follow the text.

**The colors come from the grammar of VS Code** (`extensions/vscode`), which the build embeds. Visual Studio reads TextMate grammars for files that have no content type of their own, so ours are not in this case: `Grammar` interprets the few constructs that this grammar uses, and gives the scopes to the standard classifications of Visual Studio. The themes, high contrast too, then have their colors. A new construct in the grammar needs its support in `Grammar`, and the tests say so. Brackets and folding come from `language-configuration.json`, through `ProjectType.pkgdef`. Visual Studio takes the comments of this file for languages with a TextMate grammar only, so `CommentCommands` has them.

Text goes in `Texts.resx`, and never in the code: a unit test fails for a text that is missing or that nothing uses. `Commands.vsct` has the texts of the commands, and `VSPackage.resx` those of the options pages.

To read what the server and Visual Studio say to each other, choose **Everything the server does** in the options.

## Compare, publish, import

The extension runs its own `pgdt` with `--output json` and shows what it says, as VS Code does. It never compares or plans.

| Class | Role |
|---|---|
| `Pgdt` | Runs a command: arguments, progress, cancellation, and the JSON of the result |
| `Connections` | The saved connections and their passwords |
| `CompareModel`, `PublishModel`, `ImportModel` | What each window can do, and what it says. They know no window |
| `OptionValues` | The options, to and from arguments, profiles and saved comparisons |
| `DatabaseServices` (`Windows/`) | What they ask Visual Studio: save files, open a script, ask a password, the settings and the safe |

**A model has the logic and a window has none.** The windows bind to properties such as `CanPublish`, and `tests/PGDT.VisualStudio.Tests` tests the models on any system, with the real `pgdt` and PostgreSQL. Add a rule to the model, not to the window.

- **Secrets.** A password goes to `pgdt` through its standard input, never in an argument, a file or the Output window; a test looks for it. The connection string, which is an argument and is in the Output window, never has one. A password is in the Credential Manager, or in memory only. `PasswordSafe` calls Windows itself: `IVsCredentialStorageService` of Visual Studio keeps passwords somewhere else, where a person does not find them.
- **What a person agreed with is what runs.** `PublishAsync` asks the report again, compares it with the one on the screen, and stops when it is not the same.
- **Cancel** ends `pgdt` as `Ctrl+C` does, so that PostgreSQL stops too. Windows has no signal for a program without a window, so both editors set `PGDT_CANCEL_WITH_INPUT=1` and keep the standard input open: its end cancels the command (`StandardInput` in `PGDT.Cli`). This also ends `pgdt` when the editor falls. They only kill it after 20 seconds.
- **A profile that cannot be used blocks the dialog.** A wrong value stays in the profile that `pgdt` gets, so that `pgdt` refuses it. Never replace it with the default value: a deployment would do something else than the file says.
- **The script of a deployment is a file in the temporary folder**, because the editor only opens files. Those that nobody changed for a week go away.
- **The logic also compiles for .NET 11**, for its tests, so use what both frameworks have.
- **Windows.** Take colors and styles from the theme (`ThemedDialogStyleLoader`, `EnvironmentColors`, `ThemedDialogColors`), so that dark and high contrast themes work. The style of the theme does not give its colors to the content of a `TreeView` or a `ListBox`: set their `Foreground` and `Background`. A test measures the contrast of every text of our windows, in the light and the dark theme. Each control has an `x:Name`, which is its automation id for the tests, and a text or an `AutomationProperties.Name` for a screen reader. A text that changes alone needs `LiveSetting` and `LiveRegions.Follow`.
- XAML only compiles on Windows. The commands on a selected file depend on UI context rules in `PgdtPackage`, so that the extension does not have to be loaded to show them.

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
| Comparing, publishing, importing, without the windows | `PGDT.VisualStudio.Tests`, everywhere |
| The grammar, the colors of lines | `PGDT.VisualStudio.Tests`, everywhere |
| Files, every template, builds, errors, references, the editor, the windows | `test.ps1`: about 6 minutes, on a machine with Visual Studio, which nobody uses meanwhile: one test types with the keyboard |
| What only an eye can judge | [The manual checklist](visual-studio-manual-test.md), before a release |

The integration tests use the automation model (DTE) and not the test library of Microsoft: that one needs an unlocked session, puts an extension of its own in the instance, and hides types of CPS from the test. They close the start window and the news of Visual Studio, type with the keyboard, and say on failure what the screen, the Output window and the log had. When Visual Studio does not answer any more, `stacks.cs` shows what its threads do: it happened once in ten runs on arm64, while a script opened from a template, and nobody knows why yet. **A command that is available can still show an error to a person**: read the screen when you add a page or a dialog.

**In CI**, `.github/workflows/visual-studio.yml` runs them on the machines of GitHub that have Visual Studio 2026, x64 and arm64, when a pull request changes what they test. It also installs the `.vsix` in the normal instance, as a person does. Its artifacts have the `.vsix` and pictures of the screen: `error.png`, `completion.png`, and `failed-<test>.png` when a test fails. Look at them before you ask a person to try.

**The tests that publish and import need a PostgreSQL**, and are skipped without one. In CI, the x64 machine has one. On yours, `psql` must be in the `PATH`:

```
docker run -d --name pgdt-vs -p 5499:5432 -e POSTGRES_PASSWORD=pgdt postgres:18
$env:PGDT_TEST_DATABASE = 'Host=localhost;Port=5499;Username=postgres;Password=pgdt'
```

The format check does not run there: run `dotnet format extensions/visualstudio/PGDT.VisualStudio.slnx` yourself.

## Known gaps

Found by reading the code when step 26 was reviewed, not in Visual Studio. Try each one there, then correct it or remove it from this list.

- **Suppressed warnings** of the page Database shows the evaluated `NoWarn`, to which `Sdk.targets` adds `NU5128`. Editing the box can write that code in the project file.
- **Delete** is available for a reference that an imported file declares, such as `Directory.Build.props`, and does nothing: `ReferencesTree.CanRemove` does not look at it.
- Visual Studio can add a number to the default name of a new file. For the template of an extension, the script would then create `pg_trgm1`, which does not exist.
- The project embeds every `VSPackage*.resx` with `WithCulture="false"`. A translation, `VSPackage.<language>.resx`, would not become a satellite assembly.
- There is no dialog to add an extension, a role or a `.pgpac` file as a reference: a person edits the project file.
- The publisher in `source.extension.vsixmanifest` is a name to show. The account of the Marketplace is `mgrosperrin`, as for the other extensions.
