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
- the conditions of a domain only use `VALUE` ([PGDT2033](../diagnostics/PGDT2033.md));
- a default value, a condition or the bound of a partition only uses values that the enumeration has ([PGDT2034](../diagnostics/PGDT2034.md)).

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

PGDT ignores the order of the attributes, as it does for the columns of a table: PostgreSQL cannot move them. A new attribute goes at the end, so the order in the database can be another one than in your project. A value written without names, such as `ROW(1, 'x')::address` or `'(1,x)'::address`, follows the order of the database. When a default value or a condition of your project has one and the two orders are not the same, PGDT stops ([PGDT5002](../diagnostics/PGDT5002.md)). It does not read your pre-deployment and post-deployment scripts: check them, or add new attributes at the end.

A type that becomes another sort of type, such as an enumeration that becomes a domain with the same name, is another object. PGDT refuses it ([PGDT4005](../diagnostics/PGDT4005.md)), unless you ask to drop what the source does not have: the columns that use the type are then dropped **with their data**, after the usual [check](../guides/deploying.md#data-that-would-be-destroyed). To keep the values, give the new type another name, and change the type of the columns.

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

The four steps are always in one transaction, unless you deploy with the transaction mode `none`. In this mode, a deployment that stops in the middle leaves `name_pgdt`, and you must finish or undo the replacement yourself.

The new version belongs to the role that deploys, and the rights (`GRANT`) of the old one are lost: give them again in a [post-deployment script](../guides/deploying.md#your-own-scripts).

A value is converted by its text. The attributes of a composite type keep their values by their names, also in an array or inside another type. When a value goes from an enumeration, PGDT looks for the rows that have it. When it cannot know whether the values have a place in the new version, it stops if there are any: see [data that would be destroyed](../guides/deploying.md#data-that-would-be-destroyed).

For an enumeration, this only happens with [`replaceEnums`](../reference/publish-profile.md), or `--replace-enums`:

```bash
pgdt publish --source Shop.pgpac --target "$CONNECTION" --replace-enums
```

## Not supported

- Base types, which need functions written in C ([PGDT1038](../diagnostics/PGDT1038.md)), and the option `CANONICAL` of a range, which needs one of them. Types of extensions work.
- A new version of a composite type, and in the same deployment a default value or a condition with its new attributes in a domain on this type: PostgreSQL refuses it, and nothing changes. Deploy the type first, then the domain.
- A text inside a row, such as `ROW(1, 'paid')::app.payment`, when a value of an enumeration is renamed. Write `'paid'::app.status` there: `pgdt refactor rename` then changes it.
- A table whose rows are the type of a column in another table: PostgreSQL then refuses to change the type of its columns, and the deployment fails without changing anything.
- Comments on a multirange or on the type of the rows of a table ([PGDT1044](../diagnostics/PGDT1044.md)).
- In a database, the comment of a multirange and the name of a `NOT NULL` of a domain: PGDT does not read them.
