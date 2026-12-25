# Deployment

`src/PGDT.Deployment` turns a comparison into operations, a script, a report, and a run. For users: [deploying.md](../user/guides/deploying.md).

```mermaid
flowchart LR
  C[ModelComparison] --> P[DeploymentPlanner] --> L[DeploymentPlan]
  L --> F[Preflight] --> R[PreparedDeployment]
  L --> S[DeploymentScript] --> R
  R --> T[DeploymentReport]
  S --> E[DeploymentExecutor]
```

`PreparedDeployment.CreateAsync` is the entry point for every tool: the command line today, the editors and CI later. It never changes the database. `DeploymentExecutor.RunAsync` does.

## The planner

1. **Choose.** What only the Target has is kept (`DeploymentPlan.Kept`), unless `dropObjectsNotInSource`. This is about top-level elements only: a kind of children decides for its own parts, as the columns of a table will.
2. **Ask the kinds** for the operations of each Difference (`PlanningContext.Plan`).
3. **Create dependents again.** When an operation breaks what depends on its element, each dependent is dropped before and created after, and so on until nothing changes. A dependent that has its own change, and does not need the element any more, only has to change first. One that is not in the Source, or that the user left out, is an error (PGDT4003). What belongs to a dropped element (a `DependencyKind.Automatic` dependency, such as the sequence of a `serial` column) goes with it: the plan has no step for it, does not say that it is kept, and changes what uses it first. A property that can go and come back, such as a default value that calls a function, does so instead (`GetReattached`, with `isBeside` false). One that the Source keeps is separated before and attached again after: the planner plans the properties that reference the dropped element as if they had changed (`DeploymentPlanner.Separate`).
4. **Replace side by side** what cannot change and holds data, such as a type ([ADR 0015](../adr/0015-types-are-replaced-side-by-side.md)): when `MustReplace` says so and the kind has a `SetAside`, the old version gets another name, the new one is created, the dependents move to it (`GetReattached`, for the properties that can) or are created again, and the old version is dropped. When the values can only follow by their place, as in a composite type, the new version is first created as `ReplacedElement.Transitional`, with the shape of the old one, and `Completion` brings it to the Source once nothing uses the old one. All of this is one unit: `Operation.JoinsNext` keeps the operations from the first to the last in the same transaction, also with `perBatch`, because half a replacement cannot be published again. A kind that returns `null` is dropped and created as usual.
5. **Check names** (PGDT4005) and Unverifiable properties.
6. **Order** (`OperationOrdering`).

A dependent is created again with a `Difference` whose `Recreation` says why. `PlanningContext.Plan` turns it into a drop from the Target and a creation from the Source, children and facets included, so a kind has nothing to do.

### Order

The phase comes first, and no rule crosses it: `First`, `Rename`, `Early`, `Main`, `Late`, `Final`, `References`, `Last`. What is in `First` is committed before the rest, pre-deployment scripts included. This is what makes foreign keys work: a cycle between two tables has no rule inside `Main`.

| Rule | From |
|---|---|
| What an element needs is made before it | dependencies of the Source |
| What needs an element is dropped, or changed, before it goes | dependencies of the Target |
| A parent is made before its children, and dropped after them | the ids |
| A name is free before something else takes it | `NameScope`, and `GetOtherNames` |

A soft dependency is a preference: it is forgotten if no order respects it. Among the operations that wait for nothing, drops come first, then the order of the dependency graph. Those that cannot run in a transaction come as late as they can, so that there are fewer transactions. The result depends only on the two Models.

A cycle that remains is an error with its members (PGDT4004).

## What an operation says

| Property | Set it when |
|---|---|
| `Phase` | `First` for what others can only use once it is committed, such as a new value of an enumeration: it stays if the rest fails. `Early` for a foreign key that goes, `References` for one that comes. `Late` for what completes elements that are all there. `Final` for what several elements must be ready for, such as attaching a partition ([ADR 0018](../adr/0018-partitions-only-say-what-is-their-own.md)). `Last` for what takes long and can fail alone, such as a concurrent build ([ADR 0014](../adr/0014-concurrent-builds-come-last.md)): nothing else may need it. Otherwise leave `Main` |
| `BreaksDependents` | PostgreSQL refuses the change while something uses the element, such as the type of a column that a view shows. Always true for a `Drop` |
| `BreaksElements` | PostgreSQL refuses it while other elements exist that do not depend on this one, or not in the way that the planner sees: the foreign keys to a table that a partition leaves for a while |
| `RunsAfter` | Elements must change in an order that their dependencies do not say, such as `SET LOGGED` of tables with foreign keys |
| `DataLoss` | It can destroy stored data. The Message says what |
| `DataLossCondition` | An SQL condition can tell whether there is data. It runs after the renames and before any other operation, so it uses the names of `ComparisonContext.Target`, and must work with an empty `search_path`. Without it, PGDT supposes that there is |
| `DataLossTables` | The tables that the condition reads: the one of a column, and those that hold its rows in a column of their own. In one transaction, the deployment locks them before it looks |
| `Refusal` | The operation is possible, but the user must ask for it with an option. The Diagnostic says which. The plan then has errors |
| `Roles` | The statement names roles. They are checked before anything runs (ADR 0004) |
| `NonTransactional` | PostgreSQL refuses it in a transaction |
| `RequiresExclusiveLock` | It stops all use of the table for a time that grows with the data |
| `Settings` | PostgreSQL needs a setting for this statement only, such as the search path for the text of a function. The script sets it before and resets it after |
| `SettingsWhenEarly` | It can also run before something that it only prefers to have, with other settings: the first of two functions that call each other |
| `Leaves` | The element does not use something any more from then on, which can then be dropped although a later operation uses its new version ([ADR 0019](../adr/0019-function-bodies-keep-their-text.md)) |
| `Reason` | The Difference does not show why it is needed |

Its description has no final period, because it is also a title. Rules for `Sql`: one statement, no final semicolon, every name with its schema and quotes (`ToSql()`, `SqlIdentifier.Quote`), every text with `SqlLiteral.Quote` or `SqlLiteral.DollarQuote`, and never `CASCADE`. `Element` can be a part, such as a column: only what depends on that part is then created again. This needs the dependency on the column in both Models.

## The script

`DeploymentScript.Steps` and its text are the same thing: the executor runs the first, `psql` the second. A test proves it, so change both or none.

- It is an artifact and not a screen: always in English, the same bytes on every machine. Its comments are the English texts of the Messages.
- The preparation, step 0, has the settings and the check of the roles.
- One guard for each operation with `DataLoss` comes after the pre-deployment scripts and the renames, and before any other operation: these scripts can save the data, and can also add some. In one transaction, it locks the `DataLossTables` first. With `perBatch` or `none`, someone else can still write between the guard and the operation.
- `-- pgdt: step N/M` marks each step. The number is the one of the report, of the progress and of errors.
- A name in a comment goes through `OneLine`: a line break in it would end the comment.
- User scripts are kept as written, except variables. They cannot control the transaction (PGDT4012).
- Variable values can be secret. They are in the script, because they must be, and nowhere else: not in its header, a Message or a report. `ScriptStep.Hide` removes them from what the server says about a script that uses them.

## Preflight checks

An `IPreflightCheck` looks at the plan and at the Target before anything runs, and reports Diagnostics: an error stops the deployment. Add it to `Preflight.Checks`. The report lists every check. One that reads the data of users sets `ReadsData`, and only runs for a publish.

The check of the data uses the new names, so it first does the renames in a transaction that it cancels. It leaves out what a guard will see when the project has pre-deployment scripts.

They run after planning, and not before as the plan of step 09 said: both checks need to know the operations.

### References

A Provided element is never in the plan, so `ReferencesCheck` looks at it: each one that an element of the project depends on must be in the Target. A missing one is PGDT4016, a different one PGDT4017. The check reads the dependency edges, and ignores the filters of the publish. **An edge that a kind forgets is therefore a check that nobody does.** Without a connection, between two packages, there is no check.

`DropGuardCheck` (PGDT4018) stops `dropObjectsNotInSource` without `includeSchemas` when the project has an `External` reference.

## The executor

- It runs the statements of the script one by one, and tells which step starts.
- After a failure, or when the user stops it, it cancels the open transaction, and says what stays applied (PGDT4010). A guard that finds data gives PGDT4002.
- Npgsql cuts a command at each semicolon, even inside `BEGIN ATOMIC`. A batch (`NpgsqlBatch`) sends the text as it is.
- A trial (`--dry-run`) is one transaction around everything, cancelled at the end. It skips what cannot run in one (PGDT4011), and stops with a warning when a step needs a new value of an enumeration (PGDT4015).

## Tests

`tests/PGDT.Deployment.Tests` uses the toy kinds for planning and order, and snapshots for scripts. `ElementKindScriptTests` has a snapshot for each family of real kinds. The convergence harness publishes every case and every mutation ([comparison.md](comparison.md#convergence)).
