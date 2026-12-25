# PostgreSQL Data Tools

Keep the structure of a PostgreSQL database as a project of SQL scripts. VS Code checks it while you type, and builds it into a package that you deploy with `pgdt`.

- **Problems while you type**, in all the scripts of the project: a column that does not exist, a type that you removed.
- **Completion, definitions, references and rename**, also inside functions in SQL and PL/pgSQL.
- **An explorer** of the schemas, tables, views and functions of the project, and of what it references.
- **Schema compare, publish and import**: see what is different between a project, a package and a database, choose, then change one or the other.
- **Templates** for a project and for each kind of object.

You need the [.NET SDK](https://dotnet.microsoft.com/download), version 11 or later. You do not need a database to write a project.

Run **PGDT: New Database Project...** from the command palette, or open a folder that has a `.pgproj` file. [The guide](https://github.com/mgrosperrin/pgdt/blob/main/docs/user/ide/vscode.md) says the rest.

Other extensions for SQL keep your other `.sql` files: this one only takes the scripts of a project. It sends nothing about you or your projects.
