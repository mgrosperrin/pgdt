# Compare two structures

`pgdt compare` says what is different between a **source**, the structure that you want, and a **target**, the structure that exists. It changes nothing.

```
pgdt compare --source Shop.pgproj --target "Host=db.example.com;Database=shop;Username=reader"
```

```
Source: Shop 1.2.0, package for PostgreSQL 18
Target: db.example.com:5432/shop, database on PostgreSQL 18.1

Differences: 2. To create: 1. To change: 1. To rename: 0. Only in the target: 0.

Differences
  ~ The schema app is different.
    comment: Orders → Orders and customers
  + The schema billing is missing from the target.
```

| Sign | Meaning |
|---|---|
| `+` | Only the source has the object |
| `-` | Only the target has it |
| `~` | Both have it, and it is different. Each property shows its value in the target, then in the source |

## The two sides

Each side can be:

- a **package** (`.pgpac`);
- a **project** (`.pgproj`), which PGDT builds first. This needs the .NET SDK;
- a **database**: a text with `=` or `://` is a [connection string](connecting.md).

| Question | Source | Target |
|---|---|---|
| What would my project change in this database? | the project | the database |
| What did someone change in production by hand? | the database | the package of the last version |
| Are two environments the same? | a database | the other one |
| What is new in this version? | the new package | the old one |

A project does not have to say everything. When it does not say the version of an extension, any version is right. When it does not say a comment, there must be none, except the comments that PostgreSQL gives to `public` and to extensions. The schema `public` and the extension `plpgsql`, which every new database has, are not differences either when a project does not mention them.

## Choose what to compare

| Option | Effect |
|---|---|
| `--include-schemas app,billing` | Only these schemas, and what does not belong to a schema, such as extensions |
| `--exclude-schemas audit` | Not these schemas |
| `--exclude-object-types extension` | Not these types of objects. The names are those of the [JSON output](../reference/output-formats.md), before the colon in `extension:citext` |
| `--exclude-objects "app.tmp_*,audit.*"` | Not the objects with these names. `*` replaces any text, `?` one character. Capitals count, and quotes are not needed |
| `--ignore-comments` | Not the comments |
| `--ignore-owner` | Not the owners |
| `--ignore-privileges` | Not the [privileges](../objects/security.md) |
| `--drop-privileges-not-in-source` | Also the privileges that the source does not say |

## What PGDT cannot tell

PostgreSQL does not keep the expressions that you write: it keeps what it understood, and shows it in its own words. PGDT knows most of these changes, such as parentheses. When it cannot tell whether two expressions mean the same, it does not guess: the property is in a list of its own, with a warning ([PGDT5001](../diagnostics/PGDT5001.md)), and is not a difference. `pgdt publish` still sets a default value of this list again, because that does no harm.

## In a script or in CI

With `--fail-on-diff`, the exit code is 2 when there are differences. For example, this fails when a database is no longer the one of its package:

```
pgdt compare --source "$DATABASE" --target Shop.pgpac --fail-on-diff --output markdown --output-file drift.md
```

`--output json` is for programs: see [the output formats](../reference/output-formats.md).

If both sides are databases with different passwords, `--password-stdin` reads one line for each, the source first.
