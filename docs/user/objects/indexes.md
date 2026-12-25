# Indexes

```sql
CREATE [ UNIQUE ] INDEX [ name ] ON table [ USING method ] (
  { column | function ( ... ) | ( expression ) }
    [ COLLATE collation ] [ operator class [ ( parameter = value [, ...] ) ] ]
    [ ASC | DESC ] [ NULLS { FIRST | LAST } ]
  [, ...]
)
  [ INCLUDE ( column [, ...] ) ]
  [ NULLS [ NOT ] DISTINCT ]
  [ WITH ( storage parameter = value [, ...] ) ]
  [ TABLESPACE name ]
  [ WHERE condition ];
COMMENT ON INDEX name IS 'text';
```

An index belongs to its table or its [materialized view](views.md), and can be in any file of the project. PostgreSQL makes the index of a `PRIMARY KEY`, of a `UNIQUE` or of an `EXCLUDE` itself: do not write it. See [constraints](constraints.md).

An index of a [partitioned table](partitioning.md) is in all its partitions.

`CONCURRENTLY` and `IF NOT EXISTS`, and `ONLY` for a table without partitions, are accepted and change nothing: a script says what must exist, and [an option](#without-stopping-writes) says how to create it.

PGDT checks that:

- the table, the columns, the functions, the collations, the method and the operator classes exist;
- the operator class is for the type of the column, and the type has a usual one when the script names none ([PGDT2028](../diagnostics/PGDT2028.md));
- the functions of the expressions and of the condition always give the same result for the same values ([PGDT2025](../diagnostics/PGDT2025.md));
- the method accepts what the script asks for.

## Methods

| Method | Several columns | `UNIQUE` | `ASC`, `DESC`, `NULLS` | `INCLUDE` | For `EXCLUDE` |
|---|---|---|---|---|---|
| `btree`, when the script says nothing | Yes | Yes | Yes | Yes | Yes |
| `hash` | No | No | No | No | Yes |
| `gist` | Yes | No | No | Yes | Yes |
| `spgist` | No | No | No | Yes | Yes |
| `gin` | Yes | No | No | No | No |
| `brin` | Yes | No | No | No | No |

The methods of extensions work too, such as `bloom`, or `hnsw` and `ivfflat` of `vector`, once the project has the extension. `rtree` is an old name of `gist`.

## Names

The index is in the schema of its table: write `CREATE INDEX name`, without a schema. No table, view, sequence or other index of this schema can have its name.

An index without a name gets the one that PostgreSQL gives: `orders_customer_id_idx`. **Prefer to write the name.** The generated one changes when you rename the table or a column, and depends on the other indexes without a name on the same columns ([PGDT1036](../diagnostics/PGDT1036.md)).

## Changes

| Change | What a deployment does |
|---|---|
| New index | `CREATE INDEX` |
| Index that is not in the source | `DROP INDEX`, also when you do not drop the tables that are not in the source |
| Storage parameters | `ALTER INDEX ... SET` or `RESET`. Some of them only count for what is written later: run `REINDEX` to apply them to the whole index |
| Tablespace | `ALTER INDEX ... SET TABLESPACE`. A script that says no tablespace accepts any |
| Comment | In place |
| Type of a column that the index uses | The index is dropped, then created again after the change |
| Anything else | The index is dropped, then created again |
| [Index that is not valid](../diagnostics/PGDT0019.md) in the database | The index is dropped, then created again |

The rows are never at risk. A new `UNIQUE` index fails when two rows have the same values: the deployment then stops and changes nothing.

PostgreSQL keeps expressions and conditions in its own form. PGDT compares them as it does for the [conditions of constraints](constraints.md#conditions).

## Without stopping writes

`CREATE INDEX` lets everyone read the table, but nobody can write in it until the end, and in one transaction until the end of the deployment. When an index is dropped and created again, nobody can read the table either.

With [`createIndexesConcurrently`](../reference/publish-profile.md), or `--create-indexes-concurrently`:

| Case | What a deployment does | Who waits |
|---|---|---|
| New index on a table that exists | `CREATE INDEX CONCURRENTLY` | Nobody |
| Index that a foreign key uses | `CREATE INDEX`, in the transaction: the foreign key must not be missing in the meantime | Those who write, until the end |
| Changed index | Builds the new one next to the old one, as `name_pgdt`, then drops the old one and gives its name to the new one. Queries always have an index | Everyone, for the short time of the exchange |
| Changed index on a column that goes or whose type changes, or index that is not valid | Drops the old one, then `CREATE INDEX CONCURRENTLY`. Queries have no index in the meantime | Everyone, for the short time of the drop |
| Index of a new table | `CREATE INDEX`: nobody uses the table yet | |
| Index of a partitioned table | `CREATE INDEX`: PostgreSQL has no `CONCURRENTLY` for it | Those who write, until the end |
| Index of a constraint | `ALTER TABLE`: the option changes nothing | Everyone, until the end |

This takes longer, and PostgreSQL refuses it in a transaction. These steps come after all the others are committed, so **when one fails, everything else stays applied** and only indexes are missing. An index that could not be finished stays in the database and is not valid. Publish again: PGDT drops it and creates it again.

If a deployment stops during the exchange, an index called `name_pgdt` can stay. The next deployment drops it, since it is not in the source.

## Not supported yet

- `CREATE INDEX ... ON ONLY` for a partitioned table.
- `ALTER INDEX ... ALTER COLUMN ... SET STATISTICS` and `CLUSTER`: PGDT does not read them, and creating the index again loses them.
- `COMMENT ON INDEX` for the index of a constraint is an error in a script, and a warning in a database: put the comment on the constraint.
- When a function has versions that always give the same result and others that do not, such as `date_trunc`, and PGDT does not know the types of its arguments, it does not check. PostgreSQL then refuses the index when you publish.
