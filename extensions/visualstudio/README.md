# PostgreSQL Data Tools (PGDT)

Keep the structure of a PostgreSQL database as a project of SQL scripts, next to your application in Visual Studio 2026. The project is checked while you type, and built into a package that you deploy.

- **Database projects** in your solutions, with templates for a project and for each kind of object, property pages, and references to other projects and packages.
- **Problems while you type**, in all the scripts of the project: a column that does not exist, a type that you removed.
- **Completion, definitions, references and rename**, also inside functions in SQL and PL/pgSQL.
- **Schema compare, publish and import**: see what is different between a project, a package and a database, choose, then change one or the other.

You need the [.NET SDK](https://dotnet.microsoft.com/download), version 11 or later. You do not need a database to write a project.

In **File**, **New**, **Project**, look for `PostgreSQL`. [The guide](https://github.com/mgrosperrin/pgdt/blob/main/docs/user/ide/visual-studio.md) says the rest.

Your other `.sql` files keep their editor: this extension only takes the scripts of a database project. It sends nothing about you or your projects.
