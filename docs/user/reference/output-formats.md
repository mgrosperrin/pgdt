# Output formats

## pgdt compare

`--format` chooses the format, and `--output <path>` writes it to a file in UTF-8. The language is the one of [`--locale`](cli.md#options-of-all-commands).

| Format | For |
|---|---|
| `text` | People, in a terminal. Not a contract: it can change with any version |
| `markdown` | People, in a pull request or in the summary of a CI job. Not a contract either |
| `json` | Programs |

### JSON

The schema is [compare-result.schema.json](../../schemas/compare-result.schema.json). An example:

```json
{
  "schemaVersion": 1,
  "source": { "type": "package", "name": "Shop", "postgresVersion": 18, "version": "1.2.0" },
  "target": { "type": "database", "name": "db:5432/shop", "postgresVersion": 18, "serverVersion": "18.1" },
  "summary": { "create": 0, "alter": 1, "rename": 0, "drop": 0, "unverifiable": 0 },
  "differences": [
    {
      "id": "1034026e8c74d8e4",
      "kind": "alter",
      "element": "schema:app",
      "messageId": "difference.alter",
      "arguments": { "kind": { "messageId": "schema.displayName", "arguments": {} }, "element": "app" },
      "message": "The schema app is different.",
      "properties": [
        {
          "property": "comment",
          "before": { "value": "Orders", "text": "Orders" },
          "after": { "value": "Orders and customers", "text": "Orders and customers" },
          "messageId": "property.changed",
          "arguments": {
            "property": { "messageId": "property.comment", "arguments": {} },
            "before": "Orders",
            "after": "Orders and customers"
          },
          "message": "comment: Orders → Orders and customers"
        }
      ],
      "risks": [],
      "children": []
    }
  ],
  "providedByReference": [],
  "unverifiable": []
}
```

- **`schemaVersion`** changes when a program that reads the file has to change. New fields can come without it: ignore those that you do not know.
- **`id`** is stable. The same change of the same object has the same id in another run, on another machine, and whatever else changed.
- **`before`** is what the target has, **`after`** what the source has. `null`: nothing, or the default value. `value` is the value as PGDT keeps it, and `text` the same one written in the usual way.
- **`messageId`** and **`arguments`** say the same thing as `message`, without a language. Do not read `message` in a program.
- **`children`** are the differences of the parts of an object, such as the columns of a table. The summary does not count them.
- **`providedByReference`** has the objects of the packages that the source or the target refers to. They are never differences: their own package deploys them.
- **`references`**, in `source` and `target`, has the packages that a side refers to, with their versions. It is not there for a database, which has no references.
- **`unverifiable`** has what PGDT [cannot compare](../guides/comparing.md#what-pgdt-cannot-tell).

## pgdt report

The formats are the same. The schema of the JSON is [report.schema.json](../../schemas/report.schema.json):

```json
{
  "schemaVersion": 1,
  "source": { "type": "package", "name": "Shop", "postgresVersion": 18, "version": "1.2.0" },
  "target": { "type": "database", "name": "db:5432/shop", "postgresVersion": 18, "serverVersion": "18.1" },
  "summary": { "steps": 1, "create": 1, "alter": 0, "rename": 0, "drop": 0, "dataLoss": 0, "nonTransactional": 0, "exclusiveLock": 0, "kept": 0 },
  "steps": [
    {
      "number": 1,
      "type": "operation",
      "messageId": "plan.createSchema",
      "arguments": { "schema": "billing" },
      "message": "Create the schema billing",
      "operation": "create",
      "element": "schema:billing",
      "sql": "CREATE SCHEMA \"billing\"",
      "nonTransactional": false,
      "committedFirst": false,
      "exclusiveLock": false
    }
  ],
  "kept": [],
  "risks": [],
  "checks": [{ "messageId": "preflight.roles", "arguments": {}, "message": "The roles exist", "passed": true }],
  "diagnostics": []
}
```

- **`steps`** are in the order in which they run. `reason` and `dataLoss` are there when a step has one.
- **`committedFirst`** is `true` for the steps that are committed before the others, and that stay if one of these fails: the [new values of an enumeration](../objects/types.md#new-values-of-an-enumeration).
- **`kept`** has the objects that only the target has, and that nothing drops.
- **`diagnostics`** also go to the standard error. With an error, the deployment cannot run and the exit code is 4.
