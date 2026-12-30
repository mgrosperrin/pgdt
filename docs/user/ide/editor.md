# What the editor shows

Visual Studio and VS Code use the same language server, so scripts behave in the same way in both. The extensions for [VS Code](vscode.md) and for [Visual Studio](visual-studio.md) are in development.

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

## Write faster

**Completion** proposes what the place accepts: tables after `FROM`, the columns of the tables of the query after `SELECT` or after an alias, types after the name of a column, roles after `OWNER TO`, and so on. What your project has comes first, then what PostgreSQL and your extensions have. Names come with their quotes and their schema when they need them. Templates such as `create table` write the start of a statement. In a text or in a comment, nothing is proposed.

While you write the arguments of a function, the editor shows its **signature**, or all of them when several functions have the name.

## Rename

Use Rename on the name of an object of your project. The scripts that use it change, and the rename goes to the [refactorlog](../reference/refactorlog.md), so that a deployment renames the object instead of creating a new one. This is the same as [`pgdt refactor rename`](../guides/renaming.md).

- Write the new name as in a script: `Orders` is `orders`, and a name with capitals or spaces needs quotes, `"Order lines"`.
- The new name keeps the schema. To move an object to another schema, use the command line.
- A message tells you when the old name is still in places that PGDT cannot check, such as comments, texts and bodies in PL/pgSQL, or in other open projects. It does not change them: look at the list in the output of the language server.
- The project must have no error, and nothing changes when PGDT is not sure of the result.

## Quick fixes

| When | The editor proposes to |
|---|---|
| A table, a type or a function is in a schema that the project does not search | Write its complete name |
| A function or a type is in an extension | Add the extension to the project, with its `CREATE EXTENSION` |
| The project does not declare a role or an extension | Add it to the project file. For an extension that PGDT does not know, it says which command makes its catalog |
| A schema, a table, a view or a function does not exist | Create a script for it, next to those of the same kind. Complete it: PGDT does not guess the columns |
| A name has a schema that PostgreSQL would find alone | Remove the schema. Not inside the body of a function, where it is safer to keep it |
| A column is `serial` | Use an identity column. When a database already has the table, read the deployment report first |

PGDT does not format scripts: it would lose your comments and your layout.

## Language

Descriptions and Diagnostics use the language of the editor when PGDT has it, and English otherwise.

## When something is wrong

- **The project says PGDT0030**: the .NET SDK cannot read it. See [PGDT0030](../diagnostics/PGDT0030.md).
- **The editor knows less than the build**: a package must be built or restored once before the editor can read it, unless its project is open too.
- **To report a problem**, add the log: the output window of the editor shows it. It has the paths of your files, and never the text of your scripts.
