# Output formats

`--output` chooses the format of the result of every command. `--output-file <path>` writes it to a file in UTF-8, for the commands that have a report or a script.

| Format | For | Commands |
|---|---|---|
| `text` | People, in a terminal. Not a contract: it can change with any version | all |
| `markdown` | People, in a pull request or in the summary of a CI job. Not a contract either | `compare`, `report` |
| `json` | Programs | all |
| `sarif` | Tools that show the problems of code, such as GitHub code scanning | all |

The language is the one of [`--locale`](cli.md#options-of-all-commands).

## Diagnostics

Errors, warnings and other [Diagnostics](../diagnostics/index.md) always go to the standard error, one on each line, in the format that MSBuild and editors read: `file(line,column): error PGDT0000: text`. With `json` and `sarif`, they are in the result too.

## json

The standard output has exactly one document, even when the command fails. Each command has a schema: [cli.md](cli.md) has the links. All documents have:

- **`schemaVersion`**, which changes when a program that reads the document has to change. New fields can come without it: ignore those that you do not know.
- **`diagnostics`**: `code`, `severity`, `location`, `helpLink`, and the message. When a command cannot do its work, there is nothing else, except for `report` and `publish` after they made a plan. Read the exit code first.

A message is always the same three fields. `messageId` and `arguments` never depend on the language. `message` is the text for people: do not read it in a program.

```json
{
  "schemaVersion": 1,
  "diagnostics": [
    {
      "code": "PGDT0029",
      "severity": "error",
      "messageId": "PGDT0029",
      "arguments": { "database": "db:5432/shop", "extension": "postgis" },
      "message": "The database db:5432/shop does not have the extension postgis.",
      "helpLink": "https://github.com/mgrosperrin/pgdt/blob/main/docs/user/diagnostics/PGDT0029.md"
    }
  ]
}
```

## sarif

The Diagnostics in [SARIF 2.1.0](https://docs.oasis-open.org/sarif/sarif/v2.1.0/sarif-v2.1.0.html), and not the result of the command. The paths of files start in the current folder: run the command from the root of the repository. A Diagnostic that has no place of its own gets the file that the command is about: the manifest, the project or the source. After a build, the manifest of the project gives the problems of its scripts:

```
dotnet build Shop
pgdt compile --manifest Shop/obj/Debug/Shop.build.json --output sarif > pgdt.sarif
```

## pgdt compare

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
  "unverifiable": [],
  "diagnostics": []
}
```

- **`id`** is stable. The same change of the same object has the same id in another run, on another machine, and whatever else changed.
- **`before`** is what the target has, **`after`** what the source has. `null`: nothing, or the default value. `value` is the value as PGDT keeps it, and `text` the same one written in the usual way.
- **`children`** are the differences of the parts of an object, such as the columns of a table. The summary does not count them.
- **`scripts`**, with `--with-scripts`, is how each side defines the object: `before` in the target, and `after` in the source. `null`: this side does not have it.
- **`providedByReference`** has the objects of the packages that the source or the target refers to. They are never differences: their own package deploys them.
- **`references`**, in `source` and `target`, has the packages that a side refers to, with their versions. It is not there for a database, which has no references.
- **`unverifiable`** has what PGDT [cannot compare](../guides/comparing.md#what-pgdt-cannot-tell).

## pgdt report

The schema is [report-result.schema.json](../../schemas/report-result.schema.json). An example:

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
- **`selection`** is there when you [deploy a part of the differences](../guides/deploying.md#deploy-a-part-of-the-differences): `added` has what PGDT adds because something needs it, and `leftOut` what it cannot deploy.
- With an error in **`diagnostics`**, the deployment cannot run and the exit code is 4.

## pgdt publish

The schema is [publish-result.schema.json](../../schemas/publish-result.schema.json).

- **`outcome`** is `published`, `tried` (with `--dry-run`), `nothingToDo`, `blocked` (data would be destroyed) or `failed`.
- **`lastStep`** is the number of the last step that started: after `failed`, the one that failed. The numbers are those of `pgdt report`.
- The progress goes to the standard error, as text.
