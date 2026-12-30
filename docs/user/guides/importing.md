# Import a database

`pgdt import` creates a [database project](../reference/project-file.md) from a database that exists. `pgdt update-project` brings a project that you have in line with a database.

## Create a project

```
pgdt import --connection "Host=db.example.com;Database=shop;Username=reader" --output-directory Shop
```

```
Written: Shop/Shop.pgproj, scripts: 42.
```

The folder must not exist, or be empty: PGDT never writes over your files. Then `dotnet build` builds the project. [Connect to a database](connecting.md) explains the connection string and the password. The command only reads the database.

You get:

- **The project file**, with the version of the server, the extensions and the roles that the scripts name.
- **One script per object.** The indexes, triggers, policies, comments and rights of a table are in its file, with the sequences that belong to its columns. The scripts say [what the database has](writing-definition-scripts.md), and never how to get there.
- **`import-report.md`**: what the project has, and what it does not have.
- **`packs/`**, only when the database uses [other extensions](extensions-and-catalogs.md#other-extensions) than those that PGDT knows: a description of each one, that the project references.

The same database always gives the same files. PostgreSQL does not keep the text of your definitions: comments inside a table and the layout of a query are not in the database, so they are not in the scripts. The bodies of functions are as they were written, except those in standard SQL (`BEGIN ATOMIC`).

### Choose where scripts go

| `--layout` | The table `app.orders` |
|---|---|
| `by-schema-kind`, the default | `app/Tables/orders.sql` |
| `by-kind` | `Tables/app.orders.sql` |
| `by-schema` | `app/orders.sql` |

A project does not care: move the files as you like later.

### Choose what to import

- `--include-schemas` and `--exclude-schemas` choose schemas, with commas between them.
- `--ignore-owner` and `--ignore-privileges` leave out owners and rights. Use them when they are not the same on all your servers: a project that says nothing about them does not change them.

### What the project does not have

PGDT reads the scripts again after it wrote them, and compares them with the database. It says what is missing in warnings and in `import-report.md`:

- the objects that PGDT does not manage yet ([PGDT0014](../diagnostics/PGDT0014.md)), except for [a few things](../limitations.md#reading-a-database);
- what the scripts do not say as the database does ([PGDT0032](../diagnostics/PGDT0032.md)), such as a constraint that was never validated.

When the scripts have errors, the exit code is 1. The files are there, and the errors say what to correct.

## Bring a project in line with a database

Someone changed a database by hand, and you want to keep the change:

```
pgdt update-project --project Shop.pgproj --source "Host=db.example.com;Database=shop;Username=reader"
```

```
app/Tables/orders.sql: changed.
app/Tables/refunds.sql: new.
app/Views/old_report.sql: deleted, because nothing is left in it.
Files to change: 3. Type y for yes.
```

The source can also be a package or another project. The project then says the same as the source: what the source does not have goes away from the scripts.

- **Only what differs changes.** The other statements, their layout, the comments between them and the order in a file stay. A statement that changes is written again as a whole, without the comments inside it.
- **New objects** go to new files, where the files of the project already are: PGDT recognizes the layouts above. It never writes over a file that is not in the project. A new index goes to the file of its table.
- **Nothing changes when something is wrong.** The project must build before, and PGDT compiles it with the changes before it writes them ([PGDT0033](../diagnostics/PGDT0033.md)). If something still differs, a warning says so ([PGDT0034](../diagnostics/PGDT0034.md)).

`--dry-run` only says which files would change. `--yes` does not ask, for scripts. Without an answer, the command fails and changes nothing. Commit your work first: your source control then shows each change.

### Choose the differences

`pgdt compare` gives an id to each difference. Use the same source, the project as the target, and the same options:

```
pgdt compare --source "Host=db.example.com;Database=shop" --target Shop.pgproj --output json
pgdt update-project --project Shop.pgproj --source "Host=db.example.com;Database=shop" --include 540052f79df0ace6
```

`--include` and `--exclude` can be there several times, and `--selection-file` reads a [file](deploying.md) with the ids. PGDT adds what a chosen difference needs, and says so. The options of `compare`, such as `--ignore-owner`, mean the same here.

### Renames

A database does not tell that an object was renamed. If `orders` is now `purchases`, the project gets a new table and loses the old one, and a deployment to another database would do the same, with its rows. [Rename the object](renaming.md) in the project first, then update it.
