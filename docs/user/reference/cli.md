<!-- A test writes this page from the commands: see docs/agents/cli.md. Change them, and not the page. -->
# Command line

```
pgdt <command> [options]
```

`pgdt --help` lists the commands, and `pgdt <command> --help` the options of a command. An option is written `--name value` or `--name=value`. When `[=true|false]` is there, the name alone means `true`.

The names, the [formats](output-formats.md) and the exit codes stay the same in all versions 1.x. The language never changes them.

## Commands

| Command | |
|---|---|
| [`compile`](#compile) | Checks the scripts of a project and writes its model. |
| [`extract`](#extract) | Reads the structure of a database and writes it as a package. |
| [`import`](#import) | Creates a project from a database. |
| [`update-project`](#update-project) | Changes the scripts of a project to say what a database says. |
| [`compare`](#compare) | Compares two structures: packages, projects or databases. |
| [`script`](#script) | Writes the SQL that gives the target the structure of the source. |
| [`report`](#report) | Says what a deployment would do. |
| [`publish`](#publish) | Gives a database the structure of the source. |
| [`refactor rename`](#refactor-rename) | Gives something another name or another schema: changes the scripts, and records it so that a deployment keeps the data. |
| [`refactor list`](#refactor-list) | Shows the renames that the project has recorded. |
| [`refactor prune`](#refactor-prune) | Removes recorded renames that all databases have. |
| [`catalog extract`](#catalog-extract) | Describes an extension of a database in a catalog pack, for projects that use it. |
| [`version`](#version) | Shows the version of PGDT. |

## Options of all commands

| Option | Meaning |
|---|---|
| `--output text\|json\|markdown\|sarif` | How to write the result. Without it: text. json is for programs, markdown for pull requests, and sarif for code scanning. |
| `--verbosity quiet\|normal\|detailed` | How much to say besides the result: quiet (only errors), normal, or detailed (also the SQL that publish runs). |
| `--no-color` | Never uses colors. Also: the environment variable NO_COLOR. |
| `--locale <tag>` | The language of the messages, such as en or fr. Also: the environment variable PGDT_UI_LANGUAGE. |
| `--help` | Shows this help. |

Results go to the standard output. Errors, warnings and what a command says while it works go to the standard error, except in the format `text`, where the progress is the result.

PGDT sends nothing to anyone: no telemetry, and no check for a new version.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | The command did its work. There can be warnings |
| 1 | The project has errors |
| 2 | `compare --fail-on-diff` found differences |
| 3 | `publish` would destroy data, and changed nothing |
| 4 | The command could not work: wrong arguments, no connection, a file that cannot be written |

## compile

```
pgdt compile --manifest <path>
```

Checks the scripts of a project and writes its model. The [SDK](project-file.md) runs it when you build a project: you do not need it yourself.

| Option | Meaning |
|---|---|
| `--manifest <path>` | **Required.** The build manifest: a JSON file that says what to compile. |

Formats: `text`, `json`, `sarif`. JSON: [compile-result.schema.json](../../schemas/compile-result.schema.json).

## extract

```
pgdt extract --output-file <path> [options]
```

Reads the structure of a database and writes it as a package. What the package has, and what it does not have: [Read a database](../guides/extracting.md).

| Option | Meaning |
|---|---|
| `--output-file <path>` | **Required.** The package to write. |
| `--connection <string>` | The database, such as Host=server;Database=name;Username=user. Also: the environment variables of PostgreSQL, such as PGHOST and PGPASSWORD. |
| `--auth password\|entra` | How to connect: with a password, or entra for a token of Microsoft Entra ID. Without it: password. |
| `--password-stdin` | Reads the password from the first line of the standard input. |
| `--include-schemas <a,b>` | Only reads the objects of these schemas. |
| `--exclude-schemas <a,b>` | Leaves out the objects of these schemas. |

Formats: `text`, `json`, `sarif`. JSON: [extract-result.schema.json](../../schemas/extract-result.schema.json).

## import

```
pgdt import --output-directory <path> [options]
```

Creates a project from a database. What it writes: [Import a database](../guides/importing.md).

| Option | Meaning |
|---|---|
| `--output-directory <path>` | **Required.** The folder of the project. It must not exist, or be empty. |
| `--connection <string>` | The database, such as Host=server;Database=name;Username=user. Also: the environment variables of PostgreSQL, such as PGHOST and PGPASSWORD. |
| `--auth password\|entra` | How to connect: with a password, or entra for a token of Microsoft Entra ID. Without it: password. |
| `--password-stdin` | Reads the password from the first line of the standard input. |
| `--name <name>` | The name of the project. Without it: the name of the folder. |
| `--layout by-schema-kind\|by-kind\|by-schema` | Where the scripts go: app/Tables/orders.sql, Tables/app.orders.sql or app/orders.sql. |
| `--include-schemas <a,b>` | Only reads the objects of these schemas. |
| `--exclude-schemas <a,b>` | Leaves out the objects of these schemas. |
| `--ignore-owner[=true\|false]` | Do not compare the owners of objects. |
| `--ignore-privileges[=true\|false]` | Do not compare privileges (GRANT and REVOKE). |

Formats: `text`, `json`, `sarif`. JSON: [import-result.schema.json](../../schemas/import-result.schema.json).

## update-project

```
pgdt update-project --project <path> --source <side> [options]
```

Changes the scripts of a project to say what a database says. Its ids come from `pgdt compare` with the same `--source`, the project as `--target` and the same options. See [Import a database](../guides/importing.md#bring-a-project-in-line-with-a-database).

| Option | Meaning |
|---|---|
| `--project <path>` | **Required.** The project: a .pgproj file or a build manifest. |
| `--source <side>` | **Required.** The wanted structure: a .pgpac file, a .pgproj file or a connection string. |
| `--include <id>` | Only deploys this difference, and what it needs. Its id comes from compare --output json. Can be there several times. |
| `--exclude <id>` | Does not deploy this difference, nor what needs it. Can be there several times. |
| `--selection-file <path>` | A JSON file with the ids of the differences to include and to exclude. |
| `--dry-run` | Only says what would change. |
| `--yes` | Does not ask. |
| `--auth password\|entra` | How to connect: with a password, or entra for a token of Microsoft Entra ID. Without it: password. |
| `--password-stdin` | Reads the password from the first line of the standard input. |
| `--drop-privileges-not-in-source[=true\|false]` | Take back the privileges (GRANT) that the project does not say. |
| `--exclude-objects <a,b>` | Does not compare these objects. A star replaces any text, as in app.tmp_*. |
| `--exclude-object-types <a,b>` | Does not compare these types of objects, such as extension. |
| `--exclude-schemas <a,b>` | Does not compare the objects of these schemas. |
| `--ignore-comments[=true\|false]` | Does not compare comments. |
| `--ignore-owner[=true\|false]` | Do not compare the owners of objects. |
| `--ignore-privileges[=true\|false]` | Do not compare privileges (GRANT and REVOKE). |
| `--include-schemas <a,b>` | Only compares the objects of these schemas. |

Formats: `text`, `json`, `sarif`. JSON: [update-project-result.schema.json](../../schemas/update-project-result.schema.json).

## compare

```
pgdt compare --source <side> --target <side> [options]
```

Compares two structures: packages, projects or databases. See [Compare two structures](../guides/comparing.md).

| Option | Meaning |
|---|---|
| `--source <side>` | **Required.** The wanted structure: a .pgpac file, a .pgproj file or a connection string. |
| `--target <side>` | **Required.** The current structure: a .pgpac file, a .pgproj file or a connection string. |
| `--output-file <path>` | Writes the result to this file and not to the screen. |
| `--fail-on-diff` | The exit code is 2 when there are differences. |
| `--with-scripts` | With json, also writes how each object that differs is defined on both sides. |
| `--auth password\|entra` | How to connect: with a password, or entra for a token of Microsoft Entra ID. Without it: password. |
| `--password-stdin` | Reads the password of each database from the standard input, one line for each, the source first. |
| `--drop-privileges-not-in-source[=true\|false]` | Take back the privileges (GRANT) that the project does not say. |
| `--exclude-objects <a,b>` | Does not compare these objects. A star replaces any text, as in app.tmp_*. |
| `--exclude-object-types <a,b>` | Does not compare these types of objects, such as extension. |
| `--exclude-schemas <a,b>` | Does not compare the objects of these schemas. |
| `--ignore-comments[=true\|false]` | Does not compare comments. |
| `--ignore-owner[=true\|false]` | Do not compare the owners of objects. |
| `--ignore-privileges[=true\|false]` | Do not compare privileges (GRANT and REVOKE). |
| `--include-schemas <a,b>` | Only compares the objects of these schemas. |

Formats: `text`, `json`, `markdown`, `sarif`. JSON: [compare-result.schema.json](../../schemas/compare-result.schema.json).

## script

```
pgdt script --source <side> [options]
```

Writes the SQL that gives the target the structure of the source. See [Deploy to a database](../guides/deploying.md). Every option of a [publish profile](publish-profile.md) is also an option here: `lockTimeout` is `--lock-timeout`.

| Option | Meaning |
|---|---|
| `--output-file <path>` | Writes the script to this file and not to the screen. |
| `--source <side>` | **Required.** The wanted structure: a .pgpac file, a .pgproj file or a connection string. |
| `--target <side>` | The current structure: a .pgpac file, a .pgproj file or a connection string. |
| `--profile <path>` | A publish profile: a JSON file with options and variables. The command line wins over it. |
| `--var <name>=<value>` | The value of a variable of the pre- and post-deployment scripts. Can be there several times. |
| `--include <id>` | Only deploys this difference, and what it needs. Its id comes from compare --output json. Can be there several times. |
| `--exclude <id>` | Does not deploy this difference, nor what needs it. Can be there several times. |
| `--selection-file <path>` | A JSON file with the ids of the differences to include and to exclude. |
| `--auth password\|entra` | How to connect: with a password, or entra for a token of Microsoft Entra ID. Without it: password. |
| `--password-stdin` | Reads the password of each database from the standard input, one line for each, the source first. |
| `--block-on-possible-data-loss[=true\|false]` | Stops before data is destroyed. |
| `--command-timeout <number>` | How many seconds PGDT waits for a statement. 0: as long as it takes. |
| `--create-indexes-concurrently[=true\|false]` | Create the indexes of existing tables without stopping those who write in them. It takes longer, and these steps are not in a transaction. |
| `--drop-objects-not-in-source[=true\|false]` | Drops the objects that only the target has. |
| `--lock-timeout <number>` | How many seconds a statement can wait for a lock. 0: the setting of the server. |
| `--on-unverifiable warn\|ignore\|fail` | What to do when PGDT cannot tell whether two values are the same: warn, ignore or fail. |
| `--populate-materialized-views[=true\|false]` | Fills the materialized views that the deployment creates. Otherwise, they are empty until REFRESH MATERIALIZED VIEW. |
| `--replace-enums[=true\|false]` | Replace an enumeration when some of its values go or move. The deployment converts the columns that use it, which can take long, and stops when a row has a value that goes. |
| `--statement-timeout <number>` | How many seconds a statement can run. 0: the setting of the server. |
| `--transaction-mode single\|perBatch\|none` | single: one transaction for everything that can be in one. perBatch: one for each step. none: no transaction. |
| `--drop-privileges-not-in-source[=true\|false]` | Take back the privileges (GRANT) that the project does not say. |
| `--exclude-objects <a,b>` | Does not compare these objects. A star replaces any text, as in app.tmp_*. |
| `--exclude-object-types <a,b>` | Does not compare these types of objects, such as extension. |
| `--exclude-schemas <a,b>` | Does not compare the objects of these schemas. |
| `--ignore-comments[=true\|false]` | Does not compare comments. |
| `--ignore-owner[=true\|false]` | Do not compare the owners of objects. |
| `--ignore-privileges[=true\|false]` | Do not compare privileges (GRANT and REVOKE). |
| `--include-schemas <a,b>` | Only compares the objects of these schemas. |

Formats: `text`, `json`, `sarif`. JSON: [script-result.schema.json](../../schemas/script-result.schema.json).

## report

```
pgdt report --source <side> [options]
```

Says what a deployment would do. See [Deploy to a database](../guides/deploying.md). The options that `script` also has mean the same.

| Option | Meaning |
|---|---|
| `--output-file <path>` | Writes the result to this file and not to the screen. |
| `--source <side>` | **Required.** The wanted structure: a .pgpac file, a .pgproj file or a connection string. |
| `--target <side>` | The current structure: a .pgpac file, a .pgproj file or a connection string. |
| `--profile <path>` | A publish profile: a JSON file with options and variables. The command line wins over it. |
| `--var <name>=<value>` | The value of a variable of the pre- and post-deployment scripts. Can be there several times. |
| `--include <id>` | Only deploys this difference, and what it needs. Its id comes from compare --output json. Can be there several times. |
| `--exclude <id>` | Does not deploy this difference, nor what needs it. Can be there several times. |
| `--selection-file <path>` | A JSON file with the ids of the differences to include and to exclude. |
| `--auth password\|entra` | How to connect: with a password, or entra for a token of Microsoft Entra ID. Without it: password. |
| `--password-stdin` | Reads the password of each database from the standard input, one line for each, the source first. |
| `--block-on-possible-data-loss[=true\|false]` | Stops before data is destroyed. |
| `--command-timeout <number>` | How many seconds PGDT waits for a statement. 0: as long as it takes. |
| `--create-indexes-concurrently[=true\|false]` | Create the indexes of existing tables without stopping those who write in them. It takes longer, and these steps are not in a transaction. |
| `--drop-objects-not-in-source[=true\|false]` | Drops the objects that only the target has. |
| `--lock-timeout <number>` | How many seconds a statement can wait for a lock. 0: the setting of the server. |
| `--on-unverifiable warn\|ignore\|fail` | What to do when PGDT cannot tell whether two values are the same: warn, ignore or fail. |
| `--populate-materialized-views[=true\|false]` | Fills the materialized views that the deployment creates. Otherwise, they are empty until REFRESH MATERIALIZED VIEW. |
| `--replace-enums[=true\|false]` | Replace an enumeration when some of its values go or move. The deployment converts the columns that use it, which can take long, and stops when a row has a value that goes. |
| `--statement-timeout <number>` | How many seconds a statement can run. 0: the setting of the server. |
| `--transaction-mode single\|perBatch\|none` | single: one transaction for everything that can be in one. perBatch: one for each step. none: no transaction. |
| `--drop-privileges-not-in-source[=true\|false]` | Take back the privileges (GRANT) that the project does not say. |
| `--exclude-objects <a,b>` | Does not compare these objects. A star replaces any text, as in app.tmp_*. |
| `--exclude-object-types <a,b>` | Does not compare these types of objects, such as extension. |
| `--exclude-schemas <a,b>` | Does not compare the objects of these schemas. |
| `--ignore-comments[=true\|false]` | Does not compare comments. |
| `--ignore-owner[=true\|false]` | Do not compare the owners of objects. |
| `--ignore-privileges[=true\|false]` | Do not compare privileges (GRANT and REVOKE). |
| `--include-schemas <a,b>` | Only compares the objects of these schemas. |

Formats: `text`, `json`, `markdown`, `sarif`. JSON: [report-result.schema.json](../../schemas/report-result.schema.json).

## publish

```
pgdt publish --source <side> [options]
```

Gives a database the structure of the source. See [Deploy to a database](../guides/deploying.md). The options that `script` also has mean the same.

| Option | Meaning |
|---|---|
| `--dry-run` | Runs everything, then cancels it. |
| `--source <side>` | **Required.** The wanted structure: a .pgpac file, a .pgproj file or a connection string. |
| `--target <side>` | The current structure: a .pgpac file, a .pgproj file or a connection string. |
| `--profile <path>` | A publish profile: a JSON file with options and variables. The command line wins over it. |
| `--var <name>=<value>` | The value of a variable of the pre- and post-deployment scripts. Can be there several times. |
| `--include <id>` | Only deploys this difference, and what it needs. Its id comes from compare --output json. Can be there several times. |
| `--exclude <id>` | Does not deploy this difference, nor what needs it. Can be there several times. |
| `--selection-file <path>` | A JSON file with the ids of the differences to include and to exclude. |
| `--auth password\|entra` | How to connect: with a password, or entra for a token of Microsoft Entra ID. Without it: password. |
| `--password-stdin` | Reads the password of each database from the standard input, one line for each, the source first. |
| `--block-on-possible-data-loss[=true\|false]` | Stops before data is destroyed. |
| `--command-timeout <number>` | How many seconds PGDT waits for a statement. 0: as long as it takes. |
| `--create-indexes-concurrently[=true\|false]` | Create the indexes of existing tables without stopping those who write in them. It takes longer, and these steps are not in a transaction. |
| `--drop-objects-not-in-source[=true\|false]` | Drops the objects that only the target has. |
| `--lock-timeout <number>` | How many seconds a statement can wait for a lock. 0: the setting of the server. |
| `--on-unverifiable warn\|ignore\|fail` | What to do when PGDT cannot tell whether two values are the same: warn, ignore or fail. |
| `--populate-materialized-views[=true\|false]` | Fills the materialized views that the deployment creates. Otherwise, they are empty until REFRESH MATERIALIZED VIEW. |
| `--replace-enums[=true\|false]` | Replace an enumeration when some of its values go or move. The deployment converts the columns that use it, which can take long, and stops when a row has a value that goes. |
| `--statement-timeout <number>` | How many seconds a statement can run. 0: the setting of the server. |
| `--transaction-mode single\|perBatch\|none` | single: one transaction for everything that can be in one. perBatch: one for each step. none: no transaction. |
| `--drop-privileges-not-in-source[=true\|false]` | Take back the privileges (GRANT) that the project does not say. |
| `--exclude-objects <a,b>` | Does not compare these objects. A star replaces any text, as in app.tmp_*. |
| `--exclude-object-types <a,b>` | Does not compare these types of objects, such as extension. |
| `--exclude-schemas <a,b>` | Does not compare the objects of these schemas. |
| `--ignore-comments[=true\|false]` | Does not compare comments. |
| `--ignore-owner[=true\|false]` | Do not compare the owners of objects. |
| `--ignore-privileges[=true\|false]` | Do not compare privileges (GRANT and REVOKE). |
| `--include-schemas <a,b>` | Only compares the objects of these schemas. |

Formats: `text`, `json`, `sarif`. JSON: [publish-result.schema.json](../../schemas/publish-result.schema.json).

## refactor rename

```
pgdt refactor rename --project <path> --element <name> --to <name> [options]
```

Gives something another name or another schema: changes the scripts, and records it so that a deployment keeps the data. See [Rename an object](../guides/renaming.md).

| Option | Meaning |
|---|---|
| `--project <path>` | **Required.** The project: a .pgproj file or a build manifest. |
| `--element <name>` | **Required.** What to rename, such as app.orders, app.orders.total or table:app.orders. |
| `--to <name>` | **Required.** The new name, or the new schema and the same name, such as sales.orders. |
| `--no-propagate` | Only records the rename. The scripts have the new name already, or you change them. |
| `--log <path>` | The file to record the rename in, when the project has several. |

Formats: `text`, `json`, `sarif`. JSON: [refactor-rename-result.schema.json](../../schemas/refactor-rename-result.schema.json).

## refactor list

```
pgdt refactor list --project <path>
```

Shows the renames that the project has recorded. See [Rename an object](../guides/renaming.md).

| Option | Meaning |
|---|---|
| `--project <path>` | **Required.** The project: a .pgproj file or a build manifest. |

Formats: `text`, `json`, `sarif`. JSON: [refactor-list-result.schema.json](../../schemas/refactor-list-result.schema.json).

## refactor prune

```
pgdt refactor prune --project <path> [options]
```

Removes recorded renames that all databases have. It needs `--before` or `--all`. See [Rename an object](../guides/renaming.md).

| Option | Meaning |
|---|---|
| `--project <path>` | **Required.** The project: a .pgproj file or a build manifest. |
| `--before <yyyy-MM-dd>` | Removes what was recorded before this day (UTC). |
| `--all` | Removes everything. |
| `--yes` | Does not ask. |

Formats: `text`, `json`, `sarif`. JSON: [refactor-prune-result.schema.json](../../schemas/refactor-prune-result.schema.json).

## catalog extract

```
pgdt catalog extract --extension <name> --output-file <path> [options]
```

Describes an extension of a database in a catalog pack, for projects that use it. See [Extensions and catalogs](../guides/extensions-and-catalogs.md).

| Option | Meaning |
|---|---|
| `--extension <name>` | **Required.** The extension to describe. The database must have it. |
| `--output-file <path>` | **Required.** The catalog pack to write. |
| `--connection <string>` | The database, such as Host=server;Database=name;Username=user. Also: the environment variables of PostgreSQL, such as PGHOST and PGPASSWORD. |
| `--auth password\|entra` | How to connect: with a password, or entra for a token of Microsoft Entra ID. Without it: password. |
| `--password-stdin` | Reads the password from the first line of the standard input. |

Formats: `text`, `json`, `sarif`. JSON: [catalog-extract-result.schema.json](../../schemas/catalog-extract-result.schema.json).

## version

```
pgdt version
```

Shows the version of PGDT. `pgdt --version` does the same.

Formats: `text`, `json`, `sarif`. JSON: [version-result.schema.json](../../schemas/version-result.schema.json).
