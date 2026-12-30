# Publish profile

A publish profile is a JSON file with the options of a deployment. Its name usually ends with `.publish.json`. Give it to `pgdt script`, `pgdt report` or `pgdt publish` with `--profile`.

```json
{
  "$schema": "https://raw.githubusercontent.com/mgrosperrin/pgdt/main/docs/schemas/publish-profile.schema.json",
  "connection": "SHOP_PRODUCTION",
  "variables": { "Environment": "production" },
  "lockTimeout": 5,
  "excludeSchemas": ["audit"]
}
```

A profile has no secret, so it can be in your repository. An option of the command line wins over the profile. Comments and a comma at the end of a list are allowed. Anything that PGDT does not know is an error ([PGDT0017](../diagnostics/PGDT0017.md)).

## Connection and variables

| Name | Meaning |
|---|---|
| `connection` | The name of the environment variable that has the connection string of the target. Used when there is no `--target`. In [VS Code](../ide/vscode.md#publish) and [Visual Studio](../ide/visual-studio.md#publish), it can be the name of a saved connection |
| `variables` | The values of [`${Name}`](../guides/deploying.md#variables) in the pre- and post-deployment scripts. `--var` adds others or replaces them. Give secrets with `--var`, not here |

## Options of the deployment

On the command line, `lockTimeout` is `--lock-timeout`, and so on. An option that is `true` or `false` needs no value there: `--drop-objects-not-in-source` is the same as `--drop-objects-not-in-source=true`.

| Name | Default | Effect | Example |
|---|---|---|---|
| `dropObjectsNotInSource` | `false` | Drops the [objects that only the target has](../guides/deploying.md#objects-that-only-the-target-has) | `true` |
| `blockOnPossibleDataLoss` | `true` | Stops before the first change when [data would be destroyed](../guides/deploying.md#data-that-would-be-destroyed) | `false` |
| `transactionMode` | `"single"` | `single`, `perBatch` or `none`: see [transactions](../guides/deploying.md#transactions) | `"perBatch"` |
| `lockTimeout` | `0` | How many seconds a statement waits for a lock. `0`: the setting of the server | `5` |
| `statementTimeout` | `0` | How many seconds a statement can run. `0`: the setting of the server | `600` |
| `commandTimeout` | `0` | How many seconds `pgdt publish` waits for the answer to a statement, whatever the server does. `0`: as long as it takes | `900` |
| `createIndexesConcurrently` | `false` | Creates the indexes of existing tables [without stopping those who write in them](../objects/indexes.md#without-stopping-writes) | `true` |
| `populateMaterializedViews` | `true` | Fills the [materialized views](../objects/views.md#changes) that the deployment creates. `false`: they are empty until `REFRESH MATERIALIZED VIEW` | `false` |
| `replaceEnums` | `false` | Creates an enumeration again, and converts the columns that use it, when [values go or move](../objects/types.md#types-that-are-replaced) | `true` |
| `onUnverifiable` | `"warn"` | What to do when PGDT [cannot tell](../guides/comparing.md#what-pgdt-cannot-tell) whether two values are the same: `warn`, `ignore` or `fail` | `"fail"` |

## Options of the comparison

They are the same as for [`pgdt compare`](../guides/comparing.md#choose-what-to-compare). What they leave out is never changed.

| Name | Default | Effect | Example |
|---|---|---|---|
| `includeSchemas` | `[]` | Only these schemas, and what does not belong to a schema. An extension that only the target has is then never dropped. Empty: all | `["app"]` |
| `excludeSchemas` | `[]` | Not these schemas | `["audit"]` |
| `excludeObjectTypes` | `[]` | Not these types of objects | `["extension"]` |
| `excludeObjects` | `[]` | Not the objects with these names, where `*` replaces any text | `["app.tmp_*"]` |
| `ignoreComments` | `false` | Not the comments | `true` |
| `dropPrivilegesNotInSource` | `false` | Take back the [privileges](../objects/security.md#what-a-project-does-not-say-stays) that the project does not give | `true` |
| `ignoreOwner` | `false` | Not the owners | `true` |
| `ignorePrivileges` | `false` | Not the privileges, nor the default privileges | `true` |

## In an editor

The extension of [VS Code](../ide/vscode.md) checks `*.publish.json` files and completes them. In another editor, name the schema `docs/schemas/publish-profile.schema.json` for these files.
