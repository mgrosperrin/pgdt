# Refactorlog

A refactorlog is a `*.refactorlog.json` file of the project. It says which objects have another name, so that a deployment renames them and keeps their data. [Rename an object](../guides/renaming.md) tells how to use it. [`pgdt refactor`](cli.md#refactor-rename) writes it: you seldom change it yourself.

```json
{
  "formatVersion": 1,
  "operations": [
    {
      "id": "019b8f3e-6c1a-7d52-9a53-0f0a7c1b2d3e",
      "time": "2026-05-04T09:30:00Z",
      "operation": "rename",
      "kind": "table",
      "from": "app.orders",
      "to": "app.purchases"
    }
  ]
}
```

| Property | Meaning |
|---|---|
| `formatVersion` | `1` |
| `id` | A GUID. The same id in two files counts once |
| `time` | When it was recorded, in UTC. Operations apply in this order, and in the order of the file for the same time |
| `operation` | `rename` for another name, `move-schema` for the same name in another schema |
| `kind` | What it is: see below |
| `from`, `to` | The complete names: with the schema, and with the table for a column. A name has quotes when SQL needs them |

A project can have several files: PGDT puts them together. One for each version of your product, or one for each team, makes merges easier. [refactorlog.schema.json](https://raw.githubusercontent.com/mgrosperrin/pgdt/main/docs/schemas/refactorlog.schema.json) describes the format for editors.

## Kinds

| `kind` | Example of a name | `move-schema` |
|---|---|---|
| `schema` | `app` | |
| `table` | `app.orders` | yes, with its indexes, constraints and own sequences |
| `column` | `app.orders.total` | |
| `constraint` | `app.orders.total_positive` | |
| `index` | `app.orders.by_date` (with the table) | |
| `sequence` | `app.order_number` | yes, unless it belongs to a column |
| `enum`, `composite-type`, `domain`, `range-type` | `app.status` | yes |
| `enum-value` | `app.status.paid` | |
| `attribute` | `app.address.city` | |
| `domain-constraint` | `app.positive.above_zero` | |

## Which operations a deployment does

PGDT writes nothing about its deployments in your database. It looks at the names, each time:

| Your project has | The target has | The operation |
|---|---|---|
| only the new name | only the old name | is done |
| only the new name | only the new name | was done before, and is ignored |
| only the new name | both names | is ignored, with a warning ([PGDT5003](../diagnostics/PGDT5003.md)): they are two objects |
| both names | only the old name | is ignored, with the same warning |
| not the new name | | is ignored |

You can thus deploy the same project to databases of different ages, and apply the same operations again without risk. When an object had several names, the target can have any of them.
