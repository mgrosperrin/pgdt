---
status: accepted
---

# Concurrent builds come after everything else

`CREATE INDEX CONCURRENTLY` cannot run in a transaction, so a deployment that uses it is cut in pieces, and each piece stays when the next one fails. The operations of a concurrent build have their own phase, `OperationPhase.Last`: it starts once all the other changes are committed. Before, they were in the phase `Main`, between the drop of a foreign key in `Early` and its creation in `Late`. A build that failed on two equal values left the database without the foreign key, and one that worked left it out for all the time of the build.

This amends the contract of [ADR 0006](0006-element-kind-contract-and-vertical-slices.md).

## Consequences

- When a build fails, the database has everything else, and the next deployment only builds the index.
- Nothing in another phase can need the result of a build. An index that a foreign key uses is therefore built in the transaction, even with `createIndexesConcurrently`. A kind that starts to use indexes, such as `REPLICA IDENTITY`, must respect this: `IndexPlan` looks at the dependencies on the index.
- The old version of an index stays until the new one is ready only if all that it uses stays too. Otherwise it is dropped with the other changes.
