# Visual Studio

The extension **PostgreSQL Data Tools (PGDT)** opens database projects in Visual Studio 2026, builds them, and shows their errors. It is in development: it is not in the Marketplace yet, and it does not have completion or comparisons.

## Install

1. Install the [.NET SDK](https://dotnet.microsoft.com/download), version 11 or later.
2. [Build the extension](../../agents/visual-studio-extension.md#try-it) from its source, because no version of it is published yet.
3. Close Visual Studio, and open the file `PGDT.VisualStudio.vsix`. It installs for your Windows account. PGDT uses the .NET project system: when Visual Studio does not have it, the installer asks to add it.

## Create a project

1. In **File**, **New**, **Project**, look for `PostgreSQL`, and choose **PostgreSQL Database Project**.
2. Give it a name and a folder.

The new project is for PostgreSQL 18: choose another version in its [properties](#properties). To open a project that exists, use **File**, **Open**, **Project/Solution**. A solution can have database projects next to those of an application.

## Write scripts

In Solution Explorer, right-click the project or a folder, then **Add**, **New Item**. The templates are under **PGDT**: schemas and extensions, tables, views, functions and procedures, types. Write the name of the object, such as `customer.sql`: the script has it, with quotes when PostgreSQL needs them. The other names are examples to replace, such as the schema `public` or the table `customer`.

The project has every `.sql` file of its folder. A file that you add, rename, move or delete, in Visual Studio or outside, changes nothing in the project file.

To make a script run before or after a deployment, select it, and choose **Pre-deployment script** or **Post-deployment script** as its **Build action** in the Properties window. See [concepts](../concepts.md).

## Build

**Build**, **Rebuild** and **Clean** do the same as `dotnet build`, and write the package in `bin`. A build does nothing when nothing changed. The Error List has the [Diagnostics](../diagnostics/index.md): double-click one to go to its place in the script.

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
