---
status: accepted
---

# Partitions only say what is their own, and join their table last

PostgreSQL copies the columns, the constraints and the indexes of a partitioned table to its partitions, under names that it chooses. A table that `INHERITS` gets the columns and the checks. These copies change with their origin, and PostgreSQL refuses to change most of them alone.

- **A copied constraint or index is not an element.** The reader leaves it out, and a script that has the same index as its table gets a warning. The table only keeps the names of the copies, which nobody compares, to remove them when the partition leaves.
- **A copied column is an element**, with `ImpliedBy` for its origin, because expressions, views and foreign keys use it. Its differences are left out when both sides only follow their origin.
- **A partition or a child is an element like any other table.** `ATTACH`, `DETACH`, `INHERIT` and `NO INHERIT` are only words of the plan, never of a script ([ADR 0009](0009-definition-scripts-are-create-strict.md)).

This amends the contract of [ADR 0006](0006-element-kind-contract-and-vertical-slices.md):

| New | Why |
|---|---|
| `IElementKind.IsDecidedElsewhere` | A column that only one side has is not a difference when the table that gives it says it already |
| `OperationPhase.Final`, after `Late` | A partition can only join once all the others left the place that it takes, and once both tables have the same columns and checks |
| `OperationPhase.References`, after `Final` and before `Last` | A foreign key that comes looks for the rows of the other table, which are only there once its partitions joined |
| `Operation.BreaksElements` | A partition with rows that a foreign key uses cannot leave its table, not even for a while: the foreign key goes before, and comes back after |
| `Operation.RunsAfter` | `SET LOGGED` and `SET UNLOGGED` have an order among tables that foreign keys join, and no dependency says it |
| `RiskKind.Refusal` | PostgreSQL can refuse a step because of the rows, such as one that is out of the new bounds. Nothing is lost, but one wants to know before |
| `PlanningContext.Comparison` and `IsUnchanged` | A partition keeps the copy of an index when its origin does not change: PostgreSQL then finds it, and does not build it again |

## Considered options

- **Make every copy an element.** Each index of the table would be a difference for each partition, with a name that no script has. A rename or a drop would be refused by PostgreSQL.
- **Not to have the columns of partitions.** Nothing could check a view or an index on a partition.
- **Attach in `Late`.** Two partitions that exchange their bounds need all the detaching first and all the attaching after everything else, foreign keys included, and `Late` has no such order.
- **Create foreign keys in `Late`.** This is where they were. A foreign key to a table whose partitions are not there yet finds none of the rows.

## Consequences

- A new partition key replaces the table, which has no rows itself. The partitions that the project keeps leave before and join after, with their rows.
- `NO INHERIT` checks and local columns (`IsLocal`) need care in each new feature of tables: ask what a partition gets from its table. Triggers (step 14) and policies (step 15) must.
- Attaching reads all the rows of a partition. Nothing avoids it: a check that proves the bounds would have to be made first, and this reads the rows too.
