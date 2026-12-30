---
status: accepted
---

# Visual Studio opens `.pgproj` with the Common Project System, from an in-process extension

[ADR 0002](0002-dedicated-pgproj-project-type.md) chose a dedicated `.pgproj` and kept `.csproj` as a fallback, in case Visual Studio could not open it well. A prototype (`extensions/visualstudio/spike` in commit `37c4b74`, since replaced by the real extension) shows that it can, so ADR 0002 stands and there is no fallback.

- **The project type is the one of the Common Project System (CPS)**, which Visual Studio brings. The extension registers it in a `.pkgdef` file, and has no project factory of its own.
- **The project says itself what it can do.** `PGDT.Sdk` imports the design-time targets of the .NET project system when Visual Studio has them, adds the capability `PGDT`, and brings the kinds of files and the property page as XAML rules.
- **The extension is an in-process VSSDK extension** in an SDK-style project, for the project system and for steps 27 and 28.
- **Integration tests run in the experimental instance on a developer's machine**, not in CI for now. The manual checklist of step 26 stays, for what only an eye can judge.

## What the prototype showed

Visual Studio Community 2026 18.13 (x64), .NET SDK 11.0.101, `PGDT.Sdk` as step 06 made it: the demo projects import the design-time files themselves.

### 1. Project type

Registration, all in `ProjectType.pkgdef`:

| What | Value |
|---|---|
| Project type | `{76A8F216-C60F-4B48-8E10-D46EE49D5A1C}`, which `PGDT.Sdk` already declares as `DefaultProjectTypeGuid` |
| Package that creates the project | CPS, `{3347BEE8-D7A1-4082-95E4-38A439553CC2}` |
| Capabilities known before the project loads | `AppDesigner`, `HandlesOwnReload`, `OpenProjectFile`, `PreserveFormatting`, `ProjectConfigurationsDeclaredDimensions`, `.NET` |

The registration alone is not enough. Five things were missing:

| Without it | What is needed |
|---|---|
| Visual Studio refuses the project: "it is missing some critical imports" | `Microsoft.Managed.DesignTime.targets`, which only the targets of C#, Visual Basic and F# import |
| Properties says "There are no property pages for the selection" | An `IVsProjectDesignerPageProvider` for the capability `PGDT`, and the capability `ProjectPropertiesEditor` |
| The property editor fails with `Unknown property "AssemblyName"` | Remove the page Package of .NET together with the page Application, on which it depends |
| Scripts open in the SQL Server editor, which reports false errors | An `IProjectSpecificEditorProvider` that selects the text editor |
| A reference to another project has a warning in Dependencies, although it builds | Our own target `ResolveProjectReferencesDesignTime2`: the one of .NET only knows references that end in an assembly |

With them, all of this works. A program did it through the automation model of Visual Studio, and read the dialogs on screen; nobody clicked:

- New Project, New Folder and Add New Item with our templates. Add New Item shows no template of another language, but a node "C#" remains, which has the template HTTP File: it is for every project with the capability `.NET`, which the .NET project system needs.
- File globs: adding, renaming and deleting files, in Visual Studio or on disk, never changes the project file.
- Build, Rebuild, Clean. A second build does nothing. An error is in the Error List with its file, line and column, and leads to the place.
- Properties opens a page "Database" with the six properties of the prototype, and only that page. Setting one through the page's rule writes it in the project file.
- Closing and reopening a solution.

The minimum is one `.pkgdef`, one targets file, three XAML rules and three small classes (editor, property pages, icon).

### 2. Extension model

| Need | VSSDK, in process | `VisualStudio.Extensibility`, out of process |
|---|---|---|
| Project type | Yes (prototype) | No: its project API [queries and changes](https://learn.microsoft.com/en-us/visualstudio/extensibility/visualstudio.extensibility/project/project) existing projects |
| Project and item templates | Yes (prototype) | Its documentation does not mention them |
| Language client | Yes: `Microsoft.VisualStudio.LanguageServer.Client` (18.13) | Yes, but the [documented sample](https://learn.microsoft.com/en-us/visualstudio/extensibility/visualstudio.extensibility/language-server-provider/language-server-provider) turns off a warning that the API is for evaluation |
| Tool windows | Yes, WPF | Yes, with [Remote UI](https://learn.microsoft.com/en-us/visualstudio/extensibility/visualstudio.extensibility/tool-window/tool-window) only: XAML and data, no WPF code |
| Options pages | Yes | Yes, in the [unified settings](https://learn.microsoft.com/en-us/visualstudio/extensibility/visualstudio.extensibility/settings/settings) |

The prototype tried the first two rows of VSSDK. Nothing else in this table was tried: the right column comes from the documentation, read on 2026-12-30, and steps 27 and 28 will try the rest.

One extension [can hold both models](https://learn.microsoft.com/en-us/visualstudio/extensibility/visualstudio.extensibility/get-started/in-proc-extensions), so the choice can change for one feature without touching the project system.

SDK-style extension projects are [supported since Visual Studio 18.5](https://devblogs.microsoft.com/visualstudio/sdk-style-support-for-extension-projects/). In the prototype, `dotnet build` makes the `.vsix`; installing it in the experimental instance needs `MSBuild.exe`. `VSTemplate` items lose the `.pgproj` of a project template, so templates are packed as content.

### 3. Automation

**`Microsoft.VisualStudio.Extensibility.Testing` works, but not headless.** Our test starts the experimental instance, runs inside it and passes: 38 s, a little more than 2 minutes with the start of Visual Studio.

- It needs an unlocked Windows session. With a locked one it stops at "Failed to set the foreground window".
- Its repository was archived in August 2026. It continues in `dotnet/roslyn`, supports Visual Studio 2026 and uses the version of xUnit that we use. Its packages are on the public feed `vssdk` of Microsoft, not on nuget.org.
- `RootSuffix` is mandatory for us. Without it, the harness uses the normal instance and resets its settings.
- The checks have to be in the extension, and the test calls them: the test has its own copy of `System.Collections.Immutable`, which hides the CPS methods that use that assembly.
- Not tried in CI. It would need a runner with Visual Studio 2026 and an interactive session.

**Driving the experimental instance from outside** (its automation model, and UI Automation to read what is on screen) works with a locked session too. The scenario of question 1 has 19 checks and takes 25 s.

Reading the screen matters: the command Properties was available, and the page could be written through the API, while a user saw "There are no property pages".

What stays manual: what things look like, icons, and drag and drop.

### 4. Fallback

Not needed, so not built.

### 5. NuGet and references

| | Result |
|---|---|
| Dependencies node, with Packages and Projects | Works, with the target of question 1 for projects |
| NuGet package manager | Works as is: the window opens on the project, and installing a package with the API of NuGet writes the `PackageReference` |
| A NuGet package with a Package of PGDT | Works: the project builds with it, and PGDT refuses it when it is for a newer PostgreSQL, in the Error List too |
| Add Project Reference | Works as is: the dialog lists the projects, and adding one writes the `ProjectReference` |
| Mode of a reference, Package files, `RoleReference`, `ExtensionReference` | Not offered by Visual Studio: they need rules or UI of our own |

`PackageReferences`, `ProjectReferences` and `DependenciesTree` are the capabilities that bring this. They come with the design-time targets.

## Considered options

- **`.csproj` as an alternative extension** (the fallback of ADR 0002). It avoids the registration, but shows a database as a C# project, with pages and templates that mean nothing for it.
- **Our own project factory.** Nothing needs one: CPS creates the project, and MEF components for the capability `PGDT` change what must change.
- **Our own design-time targets**, without those of .NET. We would write again the Dependencies node, NuGet and the globs.
- **Out-of-process for UI and language, in-process for projects.** An extension out of process cannot make Visual Studio slow or crash it. But the project system is in process in any case, so this means two models, two runtimes and two ways to test, with a language client that is not final. To consider again when it is.

## Consequences

- `PGDT.Sdk` gains design-time files in Part B. They only load in Visual Studio, so the command line and VS Code see no change.
- **We depend on files that Visual Studio does not document as an API**: `Microsoft.Managed.DesignTime.targets`, its capabilities, its pages and the names of its targets. An update of Visual Studio can break them, so the tests also run before each release with the current version.
- The public CPS package stops at 17.9, while Visual Studio ships newer assemblies with the same version, 17.0. The extension compiles with the public one and uses few types.
- Part B has to write a page for the NuGet package. There is nothing to hide in the Properties window: the 60 .NET properties of a project that the automation model lists are not on the screen, which only has the name and the path of the file.
- Not verified: arm64, and drag and drop.

## Changed by Part B

- **The integration tests drive the experimental instance from outside**, and do not use `Microsoft.VisualStudio.Extensibility.Testing`. They work with a locked session, need no other extension in the instance nor another feed, and test what a person can do.
- Extensions, roles and Package files have a node of our own, **Database References**. NuGet packages and projects stay in Dependencies, with a property Mode of ours.

## Changed by step 27

- **The integration tests run in CI too**, on the machines of GitHub that have Visual Studio 2026, for x64 and arm64. So arm64 is verified.
- The language client is `Microsoft.VisualStudio.LanguageServer.Client`, in process, as question 2 expected.
