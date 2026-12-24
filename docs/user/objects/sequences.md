# Sequences

```sql
CREATE SEQUENCE [ IF NOT EXISTS ] name
  [ AS { smallint | integer | bigint } ]
  [ INCREMENT [ BY ] number ]
  [ MINVALUE number | NO MINVALUE ] [ MAXVALUE number | NO MAXVALUE ]
  [ START [ WITH ] number ] [ CACHE number ] [ [ NO ] CYCLE ]
  [ OWNED BY { table.column | NONE } ];
COMMENT ON SEQUENCE name IS 'text';
```

- **The current value is data.** PGDT never compares it and never changes it, with one exception below.
- **What you do not write has the default value of PostgreSQL**: `CREATE SEQUENCE s` and `CREATE SEQUENCE s START 1` are the same.
- **`OWNED BY`** goes in `CREATE SEQUENCE`, even when the default value of the column uses the sequence. PostgreSQL would need two statements for this; PGDT writes them. The table must be in the same schema ([PGDT2009](../diagnostics/PGDT2009.md)).
- **`serial` columns** bring their own sequence. See [tables](tables.md#serial-columns).

## Changes

| Change | What a deployment does |
|---|---|
| An option | `ALTER SEQUENCE`, with all the options. PostgreSQL refuses it when the current value is outside the new limits: restart the sequence yourself first |
| New limits that have nothing in common with the old ones | The same, with `RESTART`: the current value cannot be right |
| The column that it belongs to | `ALTER SEQUENCE ... OWNED BY` |
| A sequence that is only in the target | Nothing, unless you ask to [drop what is not in the source](../guides/deploying.md). When its column or its table goes, it goes too |

## Not supported yet

`UNLOGGED` ([PGDT1021](../diagnostics/PGDT1021.md)), and the owner and rights of a sequence.
