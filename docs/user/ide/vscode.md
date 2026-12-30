# VS Code

The extension **PostgreSQL Data Tools** checks a database project while you type, shows what it has, and builds it. It is in development: it is not in the Marketplace yet.

## Install

1. Install the [.NET SDK](https://dotnet.microsoft.com/download), version 11 or later. PGDT reads and builds projects with it.
2. In VS Code, open **Extensions**, then the menu **...**, then **Install from VSIX**, and choose the file for your platform, such as `pgdt-win32-x64.vsix`.
3. Run **PGDT: Check the Installation** from the command palette (`F1`).

VS Code 1.105 or later is needed. The extension only works in a folder that you trust, because a project can run programs when it is read.

## Create or open a project

- **PGDT: New Database Project...** asks a name, a version of PostgreSQL and a folder.
- A folder that has a `.pgproj` file starts the extension. It can have several projects.

The database icon of the activity bar shows two views. **Database Projects** has the references, then the schemas and what they have: a click opens the script, and a right click copies the object as a script. It changes when you save. **Files** has the same projects as they are on the disk.

## Edit

[What the editor shows](editor.md) describes the help on scripts. A script of a project has the language **PostgreSQL (PGDT)**, at the bottom right. Other `.sql` files keep the language and the extensions that they had. To give a script of a project to another extension, click on the language and choose it: PGDT leaves it until you open it again.

**PGDT: Add Item...** creates a script from a template: a table, a view, a function and so on. From a schema or a folder of the views, it goes there.

**PGDT: Add Reference...** adds a NuGet package, a project of the workspace, or a package file. See [packages and references](../guides/packages-and-references.md).

**PGDT: Open Package...** shows the scripts of a `.pgpac` file.

## Build

**PGDT: Build** is also in **Terminal**, **Run Build Task**. The status bar says whether the project has errors, and whether its package has the last scripts. To choose the build of a workspace, write a task:

```json
{
  "version": "2.0.0",
  "tasks": [
    { "type": "pgdt", "project": "Shop/Shop.pgproj", "target": "build", "group": { "kind": "build", "isDefault": true } }
  ]
}
```

`target` is `build`, `rebuild` or `clean`. A task of your own that runs `dotnet build` can use the problem matcher `$pgdt`.

To deploy the package, use [`pgdt`](../guides/deploying.md).

## Connect to a database

**Connections** is in the bar of PGDT. A connection has a name, a server, a database, a user, an SSL mode, and either a password or [Microsoft Entra ID](../reference/cli.md). Passwords go to the safe of your system, and never to a file, to an argument or to the output. You can also let VS Code ask again in each window. When you change the server or the user, the saved password goes away.

With Entra ID, sign in first, for example with `az login`.

## Compare

**Schema Compare...** takes a project, a package or a connection on each side. The source is the wanted structure, and the target is what changes.

![A comparison between a project and a database](images/vscode-compare.png)

- Everything starts selected, except what is only in the target: tick it to drop it.
- **Compare the scripts**, or a double click, shows both sides next to each other.
- **Options** has those of [`pgdt`](../reference/cli.md). When one changes what to compare, compare again.
- A tag says when a change destroys data, stays if a later step fails, needs a right, can be refused, or cannot be verified. The first two are about a deployment of everything.

![The scripts of both sides](images/vscode-diff.png)

Then, for what is selected:

| Target | |
|---|---|
| A connection | **Generate the Script** opens it in an editor. **Publish...** changes the database |
| A package | **Generate the Script** |
| A project | **Update the Project...** changes its scripts, after the list of the files |

**Save...** writes a `.pgcompare.json` file, with the sides, the options, and what you did not select. It has the name of a connection, and nothing else of it. Open it with **Open a Comparison...**, or from the explorer.

## Publish

**Publish...** is in the menu of a project, of a connection and of a `.pgpac` file. It proposes the `*.publish.json` files of the folder. When the `connection` of a [profile](../reference/publish-profile.md) is the name of one of your connections, nothing else is asked.

Before any change, you see the numbers of steps, the checks that fail and the data that would be destroyed. Then:

- **Publish** changes the database.
- **Try, Then Cancel** runs everything that a transaction can cancel, and cancels it.
- **Read the Report** opens it, then asks again.

The report is made again after your answer: when what to do has changed in the meantime, you get the question again. When a step fails, the message says which one. You can cancel a deployment: the current transaction is rolled back, and what was committed before stays.

## Import

**Import a Database...** asks for a connection, a name, a layout and a folder, then creates a [project](../reference/cli.md) there. `import-report.md` says what the project could not take.

## Settings

| Setting | |
|---|---|
| `pgdt.server.path` | Another language server, for someone who develops PGDT |
| `pgdt.cli.path` | Another `pgdt`, for someone who develops PGDT. The extension has its own |

## When something is wrong

- **Nothing happens in a script.** Look at the language at the bottom right. If it is not PostgreSQL (PGDT), the script is not under the folder of a `.pgproj` file.
- **The project has an error icon.** The .NET SDK cannot read it: the **Problems** view says why.
- **A connection never stops asking for its password on Linux.** VS Code needs a keyring, such as GNOME Keyring: see its own messages.
- **There is no completion.** Run **PGDT: Restart the Language Server**, then **PGDT: Show the Output**. Add this output to a report: it has the paths of your files, and not the text of your scripts, unless you choose the level **Trace** with **Developer: Set Log Level**.
