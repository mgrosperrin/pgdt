# Objects of one statement

Code: `src/PGDT.Elements/DefinedObjectKind.cs` and `ObjectDefinition.cs`, and a folder for each family.

## The shared base

- **`DefinedObjectKind`** is for a kind that one statement creates, that holds no data, and of which PostgreSQL changes little more than the name. A kind gives its properties, reads its statement (`BindDefinition`) and writes it (`GetDefinition`). The base does the comment, the rename, the move, the drop and the replacement.
- **`CanAlter` and `GetChanges`** go together: the first says which differences do not need a new object, the second writes the statements for them.
- **`SetAside`** is for a kind that columns or attributes use: the old version gets another name (`RenameAside`), and `GetReattached` of the column says that it can move.
- **`ObjectDefinition`** reads a list of options as PostgreSQL does. The grammar accepts any name and any sort of value (`LOCALE = C` is a type name, `DETERMINISTIC` alone is true), so do not read a `DefElem` by hand. Everything that is wrong in the list is PGDT1062 with a reason, not a code for each option.

## Collations

Code: `src/PGDT.Elements/Collations`. For users: [collations.md](../../user/objects/collations.md).

- **`Normalize`** gives one name to a locale. From version 16 on, the server writes the ones of `icu` as language tags, whatever the script says. It drops an encoding, gives new codes to old languages (`iw` becomes `he`), and a language of three letters its short code, which PGDT does not know: such a pair is unverifiable.
- **The server's own collations are unknown, not absent**, so `ProjectCatalog.Contains` answers `null` for a name without a schema.
- **The version** is not read: it says which library the server had, not what the collation is.
- **A variable of PL/pgSQL can have a collation**, which PostgreSQL looks for when it creates the function. `PlpgsqlVariable.Collation` has it, and `DeclaredTypes` treats it like a type.
- **Not checked**: that the locale exists.

## Aggregates

Code: `src/PGDT.Elements/Aggregates`. For users: [aggregates.md](../../user/objects/aggregates.md).

- **An aggregate is a routine**: it shares the name scope `routine`, its id has the types of its arguments, and `RoutineDefinition.IsRoutine` accepts it. `ProjectCatalog` describes it, so expressions find it like a function. Statements about a `FUNCTION` also accept an aggregate (`ElementTarget.OtherKind`), those about an `AGGREGATE` do not accept a function.
- **`Routines/FunctionLink`** finds a function that an object names without its arguments, which the object gives. Operators and casts will need it too, with `isExact`. The property has the complete name, and `Rewrite` follows a rename.
- **`CREATE OR REPLACE` keeps what uses the aggregate**. `MustReplace` lists what PostgreSQL refuses to replace: the type of the result, and the names and places of the arguments.
- **Not checked**: the types that the functions give, and the value at the start.

## Event triggers

Code: `src/PGDT.Elements/EventTriggers`. For users: [event-triggers.md](../../user/objects/event-triggers.md).

- **They run during a deployment**, so they are created in the phase `Late` and dropped in the phase `Early`. Their owner is set in `Late` too.
- **They belong to the database**: the id has one part, no schema filter hides them, and a comparison with `--include-schemas` never drops one that the project does not have.
- **The names of commands** are in capital letters, sorted, as PostgreSQL stores them in capital letters. PGDT does not know the list of commands.

## Extended statistics

Code: `src/PGDT.Elements/Statistics`. For users: [statistics.md](../../user/objects/statistics.md).

- **A top-level element and not a child of the table**: it has its own schema, and does not follow the table to another one (`IElementRenamer.FollowsOwner` is for sequences only). `StatisticsKind` therefore gives the table to `ExpressionResolver` and to `ColumnKind.CompareExpressions`.
- **Its query reads the name of the table**, because kinds are read in the order of their ids, and only parents are sure to come before.
- **PostgreSQL keeps them when the type of a column changes.** What changes about them is in the phase `Late`: it would otherwise wait for the column, which waits for it.
- **Expressions have no other rule than those of a query**: a volatile function is fine.
