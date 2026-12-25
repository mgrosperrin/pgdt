# What the editor shows

Visual Studio and VS Code use the same language server, so scripts behave in the same way in both. It is in development: no extension is released yet.

## Requirements

- The .NET SDK, which the editor asks what a project has. See [getting started](../getting-started.md).
- A folder or a solution with a `.pgproj` file. A script that is in no project, or that a project excludes, has no help: PGDT does not know what its names mean.

You do not need to build, and you do not need a database.

## Problems while you type

The editor shows the same [Diagnostics](../diagnostics/index.md) as a build, for all the files of the project and not only the open ones. If you rename a column in a table, the views that use the old name show an error at once, even before you save. Click on the code of a Diagnostic to read why it is there and what to do.

When a project refers to another one that is also open, changes in the first show in the second without a build.

A problem that is about the whole project is on the first line of the `.pgproj` file.

## Find your way

| To | Use |
|---|---|
| See what an object is | Point at its name. You see its kind, its columns or its signature, its comment, and which project, package or extension it comes from. Functions and types of PostgreSQL are described too |
| Go to where it is defined | Go to definition. For an object of a package, its script opens, and you cannot change it |
| See where it is used | Find all references, in all the open projects |
| See what a file has | The outline |
| Find an object by its name | Go to symbol in workspace. You can add a kind or a schema: `table app orders` |
| Hide a statement or the body of a function | Folding |

These also work inside the bodies of functions in SQL and PL/pgSQL. A name that could be several things, or that a function builds as text, has no answer.

## Language

Descriptions and Diagnostics use the language of the editor when PGDT has it, and English otherwise.

## When something is wrong

- **The project says PGDT0030**: the .NET SDK cannot read it. See [PGDT0030](../diagnostics/PGDT0030.md).
- **The editor knows less than the build**: a package must be built or restored once before the editor can read it, unless its project is open too.
- **To report a problem**, add the log: the output window of the editor shows it. It has the paths of your files, and never the text of your scripts.
