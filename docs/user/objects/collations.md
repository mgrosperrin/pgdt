# Collations

```sql
CREATE COLLATION [ IF NOT EXISTS ] name (
  [ PROVIDER = { libc | icu | builtin }, ]
  { LOCALE = 'locale' | LC_COLLATE = 'locale', LC_CTYPE = 'locale' }
  [, DETERMINISTIC = { true | false } ]
  [, RULES = 'rules' ]
);
COMMENT ON COLLATION name IS 'text';
```

A collation says how texts are sorted and compared. `dotnet new pgdt-collation` makes one that ignores capital letters and accents.

- **The provider** is `libc`, the library of the operating system, when you do not write it. `builtin` needs PostgreSQL 17, and its locale `PG_UNICODE_FAST` PostgreSQL 18. `RULES` needs PostgreSQL 16.
- **PGDT checks the options**, with the same rules as PostgreSQL ([PGDT1062](../diagnostics/PGDT1062.md)). It cannot check that the locale exists: this depends on the server. With `libc`, `'fr_FR.utf8'` exists on some servers only. Locales of `icu` work on every server that has this library.
- **`COLLATE name`** with a name that has a schema must be a collation of the project, of PostgreSQL or of a reference ([PGDT2013](../diagnostics/PGDT2013.md)). PGDT says nothing about a name without a schema that it does not know, because each server has its own.

## Changes

| Change | What a deployment does |
|---|---|
| Comment | `COMMENT ON COLLATION` |
| Anything else | PostgreSQL cannot change a collation. PGDT renames the old one, creates the new one, moves the columns, the attributes and the domains to it, and drops the old one |
| A collation that is only in the target | Nothing, unless you ask to [drop what is not in the source](../guides/deploying.md) |

To move a column to another collation, PostgreSQL makes its indexes again and stops those who read and write the table. With a collation that finds more texts equal than before, a unique index can fail: the deployment then stops, and a transaction leaves the database as it was.

Two names of one locale are the same for PGDT: `de_DE`, `de_DE.UTF-8` and `de-DE` with `icu`, `C.UTF-8` and `C.utf8` with `libc`. The old way to write the options of `icu`, such as `de@colStrength=secondary`, is [unverifiable](../guides/comparing.md#what-pgdt-cannot-tell) when the target has another text: write `de-u-ks-level2`.

## Not supported yet

- `CREATE COLLATION name FROM other`: what it gives depends on the server. Write the options ([PGDT1021](../diagnostics/PGDT1021.md)).
- `VERSION`: it is what the library of one server says. After an upgrade of this library, `ALTER COLLATION ... REFRESH VERSION` is for the administrator of the server.
