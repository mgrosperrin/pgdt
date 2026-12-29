# Deploy to a database

Three commands start from the same plan: what to change in the **target**, a database, so that it has the structure of the **source**, usually your project.

| Command | What it does | Changes the database |
|---|---|---|
| `pgdt report` | Says what would happen, for people or for a program | no |
| `pgdt script` | Writes the SQL, to review it and to run it yourself | no |
| `pgdt publish` | Runs it | yes |

```
pgdt report  --source Shop.pgproj --target "$DATABASE"
pgdt script  --source Shop.pgproj --target "$DATABASE" --output-file deploy.sql
pgdt publish --source Shop.pgproj --target "$DATABASE"
```

The source can be a project, a package or another database, as in [`pgdt compare`](comparing.md). `report` and `script` also accept a package as the target. [Connecting to a database](connecting.md) explains the connection string, and how not to write a password in it.

```
Source: Shop 1.2.0, package for PostgreSQL 18
Target: db.example.com:5432/shop, database on PostgreSQL 18.1

Steps: 2. To create: 1. To change: 1. To rename: 0. To drop: 0.

Steps
  1. Create the schema billing
  2. Set the comment of the schema app

Checks
  Passed: The roles exist
```

Then publish. When it is done, comparing again finds no difference.

## Before you publish

- **Read the report**, above all what it drops.
- **Try it**: `pgdt publish --dry-run` runs everything in a transaction, then cancels it. The locks are real while it runs. A step that cannot run in a transaction is left out, with a warning ([PGDT4011](../diagnostics/PGDT4011.md)).
- **Have a backup.** PGDT never makes one.
- **Publish one at a time.** Nothing stops two publishes to the same database at the same moment.

## Objects that only the target has

PGDT keeps them, and the report lists them. To drop them, add `--drop-objects-not-in-source`. To keep only some, leave them out of the deployment: `--exclude-schemas`, `--exclude-object-types` and `--exclude-objects` work [as in a comparison](comparing.md#choose-what-to-compare).

This is about whole objects. The parts of an object that your project has, such as its comment, always become those of your project.

PGDT never writes `CASCADE`: it either plans what depends on an object, or stops ([PGDT4003](../diagnostics/PGDT4003.md)).

## Deploy a part of the differences

`--include` deploys only the differences that you choose, and `--exclude` leaves some out. Both take the `id` that `pgdt compare --output json` gives to each difference, and can be there several times:

```
pgdt compare --source Shop.pgpac --target "$DATABASE" --output json
pgdt report  --source Shop.pgpac --target "$DATABASE" --include 0f4b1c22a7d3e895
```

`--selection-file` reads them from a [JSON file](../../schemas/selection.schema.json): `{ "schemaVersion": 1, "include": ["0f4b1c22a7d3e895"], "exclude": [] }`.

PGDT keeps the target in one piece:

- What a chosen difference needs is deployed too, such as the schema of a new table. A message says it ([PGDT5007](../diagnostics/PGDT5007.md)).
- What needs an excluded difference is left out too, with a warning ([PGDT5008](../diagnostics/PGDT5008.md)). `--exclude` wins over `--include`.
- [Renames](renaming.md) go together: all of them, or none.

A difference is about a whole object. To choose only some columns of a table, change the project. The target does not have the structure of the source at the end: compare again to see what is left.

## Data that would be destroyed

Some steps can destroy data. The report and the script warn about each one ([PGDT4001](../diagnostics/PGDT4001.md)), without looking at the data.

By default, nothing is destroyed:

- `pgdt publish` looks after your pre-deployment scripts and before its own first change, except the [new values of an enumeration](../objects/types.md#new-values-of-an-enumeration), which come before everything. If there is data, it stops with the exit code 3 ([PGDT4002](../diagnostics/PGDT4002.md)).
- The script has the same protection, because it can run later, on data that has changed.
- With one transaction, the default, nobody can add data between this check and the change. With `perBatch` or `none`, someone still can.

If you accept the loss, use `--block-on-possible-data-loss=false`. Do not put it in a publish profile: it would be true for every later deployment too.

## Transactions

| `transactionMode` | Effect | If a step fails |
|---|---|---|
| `single` (default) | One transaction for everything | Nothing has changed, except new values of enumerations |
| `perBatch` | One transaction for each step. All the [renames](renaming.md) share one, and so do the steps of a type that is [replaced](../objects/types.md#types-that-are-replaced), and those that protect the [rows of a table](../objects/security.md#row-level-security). Locks are held for less time | The steps before stay applied |
| `none` | No transaction | Everything that ran stays applied, even a part of a step |

PostgreSQL cannot run some statements in a transaction. With `single`, PGDT commits what comes before such a step, runs it alone, and starts another transaction. The report and the script say so.

PostgreSQL can only use a new value of an enumeration once it is committed. With `single` and `perBatch`, these values come first, in a transaction of their own, and stay if the rest fails.

After a failure, correct the cause and publish again: PGDT compares again and only does what is missing.

`--lock-timeout 5` makes a step fail when it waits for more than 5 seconds for a lock. It is useful in production: a step that waits also blocks everyone who comes after it.

## Your own scripts

`PreDeploy` and `PostDeploy` of the [project file](../reference/project-file.md) are scripts that run before and after the changes, in every deployment. Write them so that they can run many times:

```sql
INSERT INTO app.country (code, name) VALUES ('FR', 'France') ON CONFLICT (code) DO NOTHING;
```

- They run in the transaction of the deployment, so they cannot have `BEGIN` or `COMMIT` ([PGDT4012](../diagnostics/PGDT4012.md)).
- They run even when nothing else changes.
- PGDT compares *before* the pre-deployment scripts run. If one of them changes the structure, the plan does not know.
- The scripts of a [package that you refer to](../reference/project-file.md) do not run.

### Variables

`${Name}` in these scripts is replaced by a value of `--var Name=value`, or of the [publish profile](../reference/publish-profile.md):

```sql
UPDATE app.settings SET value = '${Environment}' WHERE name = 'environment';
```

The value replaces the text as it is. PGDT adds no quotes and does not protect against a value that has one, so do not use a value from someone you do not trust.

The values are in the output of `pgdt script`, secrets included. They are not in its header or in the report. In what PostgreSQL says about a script that uses them, PGDT replaces them with `***`. It cannot recognize a value that the server or your script has changed, such as a part of it, so do not write a secret in an error of your own.

## Roles

PGDT never creates a role. If a step names one that the target does not have, nothing runs ([PGDT4009](../diagnostics/PGDT4009.md)). Create the roles of the project on each server first.

## Owners and privileges

A deployment gives the owners and the privileges that the project says, and leaves the others alone. [Owners, privileges and policies](../objects/security.md) has the details and the options:

- `dropPrivilegesNotInSource` takes back the privileges that the project does not give;
- `ignoreOwner` and `ignorePrivileges` leave them all out, for example in a development database without the roles of production.

A new object belongs to the role that deploys, unless the project says who owns it.

## Run the script yourself

```
psql -v ON_ERROR_STOP=1 -f deploy.sql "$DATABASE"
```

Without `ON_ERROR_STOP`, `psql` goes on after an error. The script is in English and is the same on every machine, so you can keep it with a release and compare two of them. Run it on the database that it was made for, soon: it does not compare again.

## In CI

Put what is the same in every deployment in a [publish profile](../reference/publish-profile.md), and keep the connection string in the secrets of your CI:

```
pgdt publish --source Shop.pgpac --profile production.publish.json
```

| Exit code | Meaning |
|---|---|
| 0 | Done, or nothing to do |
| 1 | The project has errors |
| 3 | Data would be destroyed. Nothing changed |
| 4 | Something else went wrong. The message says what stays changed |
