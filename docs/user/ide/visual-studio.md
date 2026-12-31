# Visual Studio

The extension **PostgreSQL Data Tools (PGDT)** opens database projects in Visual Studio 2026, helps you write their scripts, builds them, compares them with databases and publishes them. It is in development: it is not in the Marketplace yet.

## Install

1. Install the [.NET SDK](https://dotnet.microsoft.com/download), version 11 or later.
2. [Build the extension](../../agents/visual-studio-extension.md#try-it) from its source, because no version of it is published yet.
3. Close Visual Studio, and open the file `PGDT.VisualStudio.vsix`. It installs for your Windows account. PGDT uses the .NET project system: when Visual Studio does not have it, the installer asks to add it.

## Create a project

1. In **File**, **New**, **Project**, look for `PostgreSQL`, and choose **PostgreSQL Database Project**.
2. Give it a name and a folder.

The new project is for PostgreSQL 18: choose another version in its [properties](#properties). To start from a database that exists, [import it](#import). To open a project that exists, use **File**, **Open**, **Project/Solution**. A solution can have database projects next to those of an application.

## Write scripts

In Solution Explorer, right-click the project or a folder, then **Add**, **New Item**. The templates are under **PGDT**: schemas and extensions, tables, views, functions and procedures, types. Write the name of the object, such as `customer.sql`: the script has it, with quotes when PostgreSQL needs them. The other names are examples to replace, such as the schema `public` or the table `customer`.

The project has every `.sql` file of its folder, and shows the publish profiles, the comparisons and the packages that are there too. A file that you add, rename, move or delete, in Visual Studio or outside, changes nothing in the project file.

To make a script run before or after a deployment, select it, and choose **Pre-deployment script** or **Post-deployment script** as its **Build action** in the Properties window. See [concepts](../concepts.md).

While you type, the editor shows errors, proposes names, and leads to definitions: see [what the editor shows](editor.md). The usual commands of Visual Studio do it:

| To | Use |
|---|---|
| Complete a name | `Ctrl+Space` |
| Go to a definition | `F12` |
| Find all references | `Shift+F12` |
| Rename an object | `Ctrl+R`, `Ctrl+R`. Save the project file first: Visual Studio refuses the rename when it has changes that are not saved |
| See the quick fixes | `Ctrl+.` |
| Find an object of a project | `Ctrl+T` |
| Comment lines | `Ctrl+K`, `Ctrl+C` |

Only the scripts of an open database project have this. Other `.sql` files stay with the editor that you use for them, such as the one of SQL Server.

## Build

**Build**, **Rebuild** and **Clean** do the same as `dotnet build`, and write the package in `bin`. A build does nothing when nothing changed. The Error List has the [Diagnostics](../diagnostics/index.md): double-click one to go to its place in the script. An error that the editor already shows is there once, not twice.

## Properties

Right-click the project, then **Properties**.

| Page | |
|---|---|
| **Database** | The version of PostgreSQL, the default schema, the search path, the name of the package, the checks of PL/pgSQL, and what to do with warnings |
| **NuGet package** | What `dotnet pack` writes, and whether each build makes the NuGet package |

They are the [properties of the project file](../reference/project-file.md), which you can also edit: double-click the project.

## References

| To use | Do this | It is in |
|---|---|---|
| Another project of the solution | **Add**, **Project Reference** | **Dependencies** |
| A NuGet package | **Manage NuGet Packages** | **Dependencies** |
| An extension of PostgreSQL, a role, a `.pgpac` file | Double-click the project, and [write the item](../guides/packages-and-references.md) | **Database References** |

**Database References** appears with its first reference. Select a reference to change it in the Properties window: **Mode** says whether its elements are expected in the database (External) or become part of the project (Merge). **Delete** removes the reference.

## Connect to a database

**Tools**, **PostgreSQL Data Tools**, **Connections...** A connection has a name, a server, a database, a user, an SSL mode, and either a password or [Microsoft Entra ID](../reference/cli.md). You can also add one where you choose a database.

Passwords go to the safe of Windows (Credential Manager, **Windows Credentials**, with a name that starts with `PGDT:`), and never to a file, to an argument or to the output. Without the box **Keep it in the safe of Windows**, Visual Studio forgets the password when it closes. When you change the server or the user, the saved password goes away.

With Entra ID, sign in first, for example with `az login`.

## Compare

**Tools**, **PostgreSQL Data Tools**, **Schema Compare**, or a right click on a project. Choose a project, a package or a connection on each side: the source is the wanted structure, and the target is what changes. Then **Compare**. PGDT saves the files that are open first.

- Everything starts selected, except what is only in the target: tick it to drop it.
- A double click, or `Enter`, shows how both sides define an object, in the window of Visual Studio for differences. `Space` changes what is selected.
- **Options** has those of [`pgdt`](../reference/cli.md). When one changes what to compare, compare again.
- **⚠** says when a change destroys data, stays if a later step fails, needs a right, can be refused, or cannot be verified. The first two are about a deployment of everything.

Then, for what is selected:

| Target | |
|---|---|
| A connection | **Generate the Script** opens it in an editor. **Publish...** changes the database |
| A package | **Generate the Script** |
| A project | **Update the Project...** changes its scripts, after the list of the files |

**Save...** writes a `.pgcompare.json` file, with the sides, the options, and what you did not select. It has the name of a connection, and nothing else of it. [VS Code](vscode.md) reads the same files. To open one, put it in the folder of a project, right-click it in Solution Explorer, and choose **Open the Comparison**.

## Publish

Right-click a project, a `.pgpac` file or a `.publish.json` file, then **Publish...** Choose the target. When the `connection` of a [profile](../reference/publish-profile.md) is the name of one of your connections, it is already there.

Before any change, you see the steps, the checks that fail and the data that would be destroyed. Then:

- **Publish** changes the database. When this destroys data, you have to agree first.
- **Try, Then Cancel** runs everything that a transaction can cancel, and cancels it.
- **Generate the Script** opens the script in an editor, and changes nothing.
- **Save As...** writes the options in a publish profile.

The report is made again just before the deployment: when what to do has changed in the meantime, you see the new one, and nothing happens. When a step fails, the message says which one. You can cancel a deployment: the current transaction is rolled back, and what was committed before stays.

## Import

**File**, **New**, **Import a Database...** asks for a connection, a name, a folder and a layout, creates a [project](../reference/cli.md) there and opens it. The window closes, unless the project could not take everything: it says what, and so does `import-report.md`.

## Options

**Tools**, **Options**, **PostgreSQL Data Tools**, **Language Server**. Restart the language server after a change.

| Option | |
|---|---|
| Path of the language server | Another program than the one of the extension, for someone who works on PGDT |
| Details in the Output window | **Messages** for what you should read, **Everything the server does** to look for a problem |

## When something is wrong

- **No help in a script**: the script must be in a project of the open solution. Then look at the Output window, **Show output from: PGDT**.
- **The help stopped**: **Tools**, **PostgreSQL Data Tools**, **Restart the Language Server**. It also starts again when it stops alone, unless this happens too often.
- **A comparison or a deployment fails**: the message is the one of `pgdt`, whose complete output is in the Output window. The extension has its own `pgdt`, of the same version.
- **To report a problem**, choose **Everything the server does** in the options, do the same again, and add the text of the Output window. It has the paths of your files, and never the text of your scripts.
