# Types and domains

```sql
CREATE TYPE name AS ENUM ( [ 'value' [, ...] ] );

CREATE TYPE name AS ( [ attribute type [ COLLATE collation ] [, ...] ] );

CREATE TYPE name AS RANGE (
  SUBTYPE = type
  [, SUBTYPE_OPCLASS = operator class ] [, COLLATION = collation ]
  [, SUBTYPE_DIFF = function ] [, MULTIRANGE_TYPE_NAME = name ]
);

CREATE DOMAIN name [ AS ] type [ COLLATE collation ] [ DEFAULT expression ]
  [ NOT NULL | NULL ] [ [ CONSTRAINT name ] CHECK ( condition ) ] [ ... ];

COMMENT ON TYPE name IS 'text';
COMMENT ON DOMAIN name IS 'text';
COMMENT ON COLUMN type.attribute IS 'text';
COMMENT ON CONSTRAINT name ON DOMAIN domain IS 'text';
```

| To describe | Use |
|---|---|
| One value of a short list that seldom changes | An enumeration (`ENUM`) |
| One value with conditions, such as an e-mail address | A domain |
| Several values that go together, such as an address | A composite type |
| All the values between two bounds | A range |

When a list of values changes often, or when values must go, a table and a foreign key are easier to change than an enumeration.

A type can be in any file, before or after what uses it. Its arrays (`name[]`) come with it, and so does the multirange of a range. The rows of a table are a type too: a column can have the type `customer` when there is a table `customer`.

A type and a table, a sequence or another type of the same schema cannot have the same name. A type with the name of a type of PostgreSQL, such as `date`, must be written with its schema: `public.date`.

PGDT checks that:

- the types, the collations, the functions and the operator classes exist;
- an enumeration does not have a value twice ([PGDT1039](../diagnostics/PGDT1039.md)) or too long ([PGDT1040](../diagnostics/PGDT1040.md)), and a composite type does not have an attribute twice ([PGDT1041](../diagnostics/PGDT1041.md));
- a type can have values: `trigger` or `anyelement` cannot be the type of a column ([PGDT2032](../diagnostics/PGDT2032.md));
- the conditions of a domain only use `VALUE` ([PGDT2033](../diagnostics/PGDT2033.md)).

`ALTER TYPE` and `ALTER DOMAIN` are errors in a project: change the `CREATE` statement, and PGDT finds what to do.

## Changes

| Change | What a deployment does | Data |
|---|---|---|
| New value of an enumeration, at any place | `ALTER TYPE ... ADD VALUE`, [before everything else](#new-values-of-an-enumeration) | |
| Value of an enumeration that goes or moves | An error ([PGDT4014](../diagnostics/PGDT4014.md)), unless you ask to [replace the type](#types-that-are-replaced) | **Blocked if a row has a value that goes** |
| New attribute | `ALTER TYPE ... ADD ATTRIBUTE`, at the end. It is `NULL` in the rows that exist | |
| Attribute that goes | `ALTER TYPE ... DROP ATTRIBUTE` | **Blocked if a column has values of the type** |
| Type or collation of an attribute | `ALTER TYPE ... ALTER ATTRIBUTE ... TYPE`. When a column uses the type, the type is replaced | **Blocked if the new type may not have room for the values** |
| Default value or `NOT NULL` of a domain | `ALTER DOMAIN`. PostgreSQL checks the rows | |
| Condition of a domain | `ALTER DOMAIN ... ADD CONSTRAINT`, after a `DROP CONSTRAINT` if it existed. PostgreSQL checks the rows | |
| Type or collation of a domain | The domain is replaced | **Blocked if the new type may not have room for the values** |
| Name of a multirange | `ALTER TYPE ... RENAME` | |
| Anything else about a range | The range is replaced | **Blocked if the new type may not have room for the values** |
| Comment | In place | |
| Type that is not in the source | Kept, unless you ask to [drop objects](../guides/deploying.md#objects-that-only-the-target-has) | |

When a row does not respect a new condition of a domain, PostgreSQL refuses it: the deployment stops and changes nothing.

PGDT ignores the order of the attributes, as it does for the columns of a table: PostgreSQL cannot move them.

### New values of an enumeration

PostgreSQL refuses to use a new value before it is committed. A deployment therefore adds the new values first, before the pre-deployment scripts, in a transaction of their own. Default values, conditions and your scripts can then use them.

- If the rest of the deployment fails, **the new values stay**. They do no harm, and the next deployment goes on from there.
- With `--dry-run`, nothing is committed. If something uses a new value, the trial stops there and says so ([PGDT4015](../diagnostics/PGDT4015.md)).

### Types that are replaced

When PostgreSQL cannot change a type, the deployment:

1. gives another name to the old version, `name_pgdt`;
2. creates the new version;
3. converts each column that uses the type, alone, in an array or inside another type. Conditions, indexes, default values and generated columns that depend on the type are made again;
4. drops the old version.

**This rewrites the tables, and nobody can use them until the end.** Look at the report before you do it on a large database.

A value is converted by its text. The attributes of a composite type go by their names. When a value goes from an enumeration, PGDT looks for the rows that have it. When it cannot know whether the values have a place in the new version, it stops if there are any: see [data that would be destroyed](../guides/deploying.md#data-that-would-be-destroyed).

For an enumeration, this only happens with [`replaceEnums`](../reference/publish-profile.md), or `--replace-enums`:

```bash
pgdt publish --source Shop.pgpac --target "$CONNECTION" --replace-enums
```

## Not supported

- Base types, which need functions written in C ([PGDT1038](../diagnostics/PGDT1038.md)), and the option `CANONICAL` of a range, which needs one of them. Types of extensions work.
- Renames: a value, an attribute or a type with another name is a new one, and the old one goes.
- A table whose rows are the type of a column in another table: PostgreSQL then refuses to change the type of its columns, and the deployment fails without changing anything.
- The comment of a multirange, and the name of a `NOT NULL` of a domain: PGDT does not read them.
