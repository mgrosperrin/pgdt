---
status: accepted
---

# Renames come first, one at a time

A Refactorlog tells which elements have another name ([ADR 0003](0003-no-metadata-in-target-database.md)). The contract of [ADR 0006](0006-element-kind-contract-and-vertical-slices.md) had only a map of names, given to the comparison, and each kind planned its own rename among its other changes. This fails as soon as something else has the old name in it: a type in a column, a table in an expression, or a second rename that waits for the first one.

PostgreSQL knows objects by number: a rename changes the text of everything that uses the object, and nothing else. PGDT does the same with a Model.

- **`ModelRenamer`** gives a Model as PostgreSQL would leave the database: ids, children, references, names in expressions and types, and the sequences that follow their table to another schema.
- **`IElementRenamer`** gives the SQL for one rename or one move, and says what it cannot do. **`IPartRenamer`** is for names that are not elements, such as the values of an enumeration. **`INameRewriter`** changes the names in the texts of a kind; a rule in `tests/Shared` asks for it when a kind has an expression or a type.
- **The Target is renamed before it is compared.** `ComparisonContext.Target` already has the names of the Source, so no kind has to translate one. `Difference.RenamedFrom` remembers the old id, for reports.
- **`OperationPhase.Rename`** comes right after `First` and the pre-deployment scripts, before the guards of the data and everything else. Each operation runs when its new name is free (`RenameOrdering`), in any set of names: a table cannot have the name of an index. This is not always the order of the log, because a database can have a part of it already. When a table and a sequence exchange their names, one of them has a third name for a moment. All the renames of a deployment are in one transaction, even when each step has its own: the log only knows the names before and after, not those of the middle.
- **`RenameMatcher`** decides which operations are still to do, from the two Models only. An operation counts when the Source has the new name and not the old one, and the Target the old one and not the new one. A chain counts from any place in it. When a side has both names, PGDT5003 says so and nothing is renamed. When something else has the new name in the Target, PGDT5004 stops the deployment: a new empty object would hide the data. When two things had the same name one after the other, the Target has the first one: with the second one, the first would already have its new name. If the first is no longer in the project, nobody can tell, and PGDT5003 says so.

`pgdt refactor rename` changes the scripts. **It does not ask each kind where a name can be.** `RenameEngine` knows the Model that the project must have after the rename, from `ModelRenamer`. It tries the places that have the old name, compiles, compares, and keeps what brings the scripts closer. It only accepts scripts that give exactly this Model.

## Considered options

- **Let the planner translate names**, as before. Every kind and every new property had to think of it, and the mistakes were silent.
- **Edit the scripts from the source spans of references**, as the plan of step 18 said. The compiler has no span for a name in a type, in an expression or in a text such as `nextval('app.numbers')`. Each kind would have to give them all, and nothing would show a missing one.
- **Detect a rename from two similar structures.** A wrong guess keeps the data of one thing under the name of another.

## Consequences

- A new kind gets the renames in its scripts for nothing. It writes the SQL of the rename, and `INameRewriter` when it has names in a text.
- The engine compiles the project several times. The compiler is incremental, and only files that change are read again.
- The sequence of a `serial` column needs no operation. When a column owns one sequence on each side, and nobody chose the name of the one in the Source, it is the same one and takes this name. Without a rename of the column or of its table, both must also have the same options. Another sequence would start again from 1.
- Other generated names, such as `orders_pkey`, stay in a database when their table is renamed. `pgdt refactor rename` records a rename for each of them. After a rename that someone writes by hand, they are dropped and created again.
- PostgreSQL leaves the name of a multirange when its range gets another one. PGDT renames both when the multirange has the usual name.
- A pre-deployment script runs before the renames and sees the old names.
