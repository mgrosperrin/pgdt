# Partitions and inheritance

```sql
CREATE TABLE name ( ... )
  PARTITION BY { RANGE | LIST | HASH } ( { column | ( expression ) } [ COLLATE collation ] [ operator class ] [, ...] );

CREATE TABLE name PARTITION OF table [ ( { column [ options ] | constraint } [, ...] ) ]
  { FOR VALUES FROM ( value [, ...] ) TO ( value [, ...] )
  | FOR VALUES IN ( value [, ...] )
  | FOR VALUES WITH ( MODULUS number, REMAINDER number )
  | DEFAULT }
  [ PARTITION BY ... ];

CREATE TABLE name ( ... ) INHERITS ( table [, ...] );
```

Each partition is a table of the project, with its own `CREATE TABLE`, in any file. A partition can have partitions too. Write what must exist: `ATTACH PARTITION`, `DETACH PARTITION` and `INHERIT` are errors ([PGDT1015](../diagnostics/PGDT1015.md)), and a deployment uses them when it needs them.

```sql
CREATE TABLE app.events (
    id bigint GENERATED ALWAYS AS IDENTITY,
    created_at date NOT NULL,
    body jsonb,
    PRIMARY KEY (id, created_at)
) PARTITION BY RANGE (created_at);
CREATE INDEX events_created_at ON app.events (created_at);

CREATE TABLE app.events_2025 PARTITION OF app.events FOR VALUES FROM ('2025-01-01') TO ('2026-01-01');
CREATE TABLE app.events_rest PARTITION OF app.events DEFAULT;
```

PGDT checks that:

- the bounds go with the partition key ([PGDT2050](../diagnostics/PGDT2050.md));
- no row can be in two partitions ([PGDT2051](../diagnostics/PGDT2051.md));
- each key has the columns of the partition key ([PGDT2052](../diagnostics/PGDT2052.md));
- a bound only uses values that the enumeration has ([PGDT2034](../diagnostics/PGDT2034.md)).

## What a partition gets from its table

The columns, the constraints and the indexes of a partitioned table are in all its partitions. Write them once, for the table. PGDT does not show those of the partitions in a comparison, and never changes them alone.

A partition can have what its table does not: indexes, checks, foreign keys, another default value, `NOT NULL`, storage parameters, a tablespace. **An index that is the same as one of its table is a mistake** ([PGDT2056](../diagnostics/PGDT2056.md)): PostgreSQL would keep only one.

## Partitions that the project does not have

Many applications create their partitions while they run, one for each month for example. They are then only in the target. A deployment leaves them alone, unless you ask to [drop what is not in the source](../guides/deploying.md#objects-that-only-the-target-has). In this case, exclude them by name: `"excludeObjects": ["app.events_*"]`.

They get the changes of their table, as all partitions do.

## Changes

| Change | What a deployment does | Data |
|---|---|---|
| New partition | `CREATE TABLE ... PARTITION OF` | PostgreSQL refuses it if the default partition has rows for it |
| Partition that is only in the target | Nothing, or `DROP TABLE` | **Blocked if it has rows** |
| Other bounds, or another table | `DETACH PARTITION`, then `ATTACH PARTITION` at the end | The rows stay. PostgreSQL refuses the change if a row is out of the new bounds. Foreign keys to the table are dropped before and created again after |
| A table becomes a partition, or the reverse | `ATTACH PARTITION` or `DETACH PARTITION` | The rows stay |
| Partition key, or a table that is now partitioned or not any more | The table is dropped and created again. The partitions that the project keeps leave it before, and come back | The rows of the partitions that stay are kept. **Blocked if others would be lost** |
| Index or key, when a table becomes a partition | An index that matches the one of the table is used. PostgreSQL builds the others, and nobody can write in the table in the meantime | Not touched |
| Column, constraint or index of the table | The change of the table. PostgreSQL makes it in all the partitions | As for [any table](tables.md#changes) |

`ATTACH PARTITION` reads all the rows of the partition, and nobody can use it in the meantime. The report and the comparison say so before you publish: look for the risk `refusal`.

To give the rows of a normal table to partitions, or to divide a partition, move the rows in a [pre-deployment script](../guides/deploying.md): PGDT does not know which rows go where.

An index of a partitioned table stops those who write in its partitions while it is built, also with `createIndexesConcurrently`: PostgreSQL has no `CONCURRENTLY` for it.

## Inheritance

A table that `INHERITS` has the columns and the checks of the others, and its own rows. It does not get their keys nor their indexes. When it writes a column that it inherits, the type must be the same ([PGDT2055](../diagnostics/PGDT2055.md)). A check with `NO INHERIT` stays in its table. The same table cannot be twice after `INHERITS` ([PGDT2066](../diagnostics/PGDT2066.md)).

| Change | What a deployment does |
|---|---|
| New parent | The missing columns and checks are added, then `INHERIT` |
| Parent that goes | `NO INHERIT`. The columns that the project does not have any more are dropped, which is **blocked if they have values**. A check that the table got from it stays: PostgreSQL makes it one of the table, and a deployment drops it if the project does not have it |

For new projects, prefer partitions: PostgreSQL knows where the rows are, and keys work.

## Not supported yet

- `CREATE INDEX ... ON ONLY` for a partitioned table: PGDT creates its index in all the partitions.
- `REPLICA IDENTITY USING INDEX` with an index that a partition gets from its table: PostgreSQL chooses the name of this index.
- An expression of a generated column that is not the same in a partition and in its table.
- A new identity column in a partitioned table that already has partitions, before PostgreSQL 17: PostgreSQL refuses it. Add the column without `GENERATED ... AS IDENTITY`, or upgrade first.
- PGDT cannot tell whether two bounds are the same when a value is written in an unusual way, such as `'January 1, 2025'`. The bounds then stay as they are, with a warning ([PGDT5001](../diagnostics/PGDT5001.md)). Write dates as `'2025-01-01'`.
