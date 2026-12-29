# Types and domains

Code: `src/PGDT.Elements/Types`. For users: [types.md](../../user/objects/types.md). Decision: [ADR 0015](../../adr/0015-types-are-replaced-side-by-side.md).

## Decisions

- **Six kinds**: `enum`, `composite-type` with its children `attribute`, `range-type`, `domain` with its children `domain-constraint`. The four top-level ones share the set of names `type` (`TypeNames.Scope`) with the rows of tables. Sequences take a name in it too, because PostgreSQL refuses a sequence with the name of a type.
- **Arrays, multiranges and row types are not elements.** `ProjectCatalog` makes them from the element that brings them. The readers leave them out: a composite type of `pg_class` has the relation kind `c`, and only those with `typtype` `e`, `r` and `d` are read.
- **A comment on an attribute is `COMMENT ON COLUMN`**: the target has no kind of its own, and the assembler finds the parent in both sets of names.
- **The position of an attribute is not compared**, as for a column.
- **`NOT NULL` of a domain is a property.** Since PostgreSQL 17 it is also a constraint: the reader gives it to the domain as one of its parts, so nobody hears about its name.
- **A domain copies the default value of the domain under it**, at the moment when it is created. The resolver does the same, so both sides have it. A domain over an array of a domain does not.
- **`DEFAULT NULL`** hides the default value of a domain, so it only disappears when the type is not a domain.
- **Names of the checks of a domain** are generated in the schema, with `GeneratedName`, as PostgreSQL does.

## The types of a project in expressions

`ProjectCatalog` is the `ICatalog` that resolvers use: the types of the project first, then the catalogs. It asks the symbols, so that an element is only resolved again when the answer changes. `FindOwner` gives the element behind a type, whatever its form. `Use` adds the dependency on the extension that brings a name.

An expression that uses a column depends on the type of this column: PostgreSQL keeps constants of the type in the expression, so a replaced type needs a new expression. The server says it only when there is such a constant, and the project always does.

For a comparison, `TypeNames.WithDomains` completes the `ExpressionTypes` with what only the Model knows: the type under a domain, the bounds of a range, the attributes of a composite type, and which types are enumerations. `AddedCasts` needs them to tell which casts the server added. They come from the database side, because it added the casts.

PostgreSQL compares a value of a domain as one of its base type. `IN` with a domain gives an array of the base type (`CallTypes.CommonType`). It refuses to compare a domain on an enumeration with a text: PGDT does not see this error, nor any other operator that does not exist for its types.

The server writes a constant of a domain through the type under it: `'1'::positive` is stored as `(1)::positive`, and `ARRAY['a']::e[]` as `ARRAY['a'::e]`. `AddedCasts` gives both sides the same form. The case `type-values` has the list.

A text between quotes that becomes a value of an enumeration must be one of its values (PGDT2034): a default value, a cast, or the other side of a comparison. The same goes for an argument of a function of the project, and for a value that a function in `sql` writes in a column. A text inside an array (`'{a,b}'::e[]`) is not checked.

`LIKE` accepts a composite type, as PostgreSQL does. A statement about what has no element, such as `COMMENT ON TYPE` for a multirange or for the rows of a table, is PGDT1044 and not an unknown name.

## Replacing a type

`TypeNames.SetAside` renames the old version to a free name (`<name>_pgdt`). `RangeTypeKind` also renames the multirange and the constructors of both, in a `DO` block: their arguments can have new names by then, and only the server knows which. The same happens when only the name of the multirange changes. The constructors of a multirange are in the schema of the range, whatever the schema of the multirange: `RangeTypeKind.ConstructorScope` has their names, and `ProjectCatalog.FindRoutines` looks there.

`ColumnKind.GetReattached` tells the planner that a column can move to the new version. `ColumnPlan` drops the default value, converts the column and sets the default value again. The conversion always goes through the text, `x::text::app.e`: it works at any depth, in arrays, domains and other types.

The text of a composite value has no names, only places. `CompositeTypeKind.SetAside` therefore creates the new version with the attributes of the old one in the same order (`Transitional`). One that goes has the type `text`, which accepts any value. Once all columns are converted, `Completion` adds and drops attributes, which PostgreSQL does by name. In the database, the attributes are then not in the order of the project, as after any `ADD ATTRIBUTE`.

The operation that converts a column has `Reattaches`: what follows it, such as the new default value, waits for the `Completion`, because it can use the new attributes. A domain on a replaced composite type cannot wait: it is created with its default value and its conditions while the type is transitional.

**The order counts where an expression writes a row.** `ROW(1, 2)::app.c` gives values to places, and the same text means something else when the places are others: no Difference shows it. `RowOrder` reports it (PGDT5002) for composite types and for tables, whose rows are a type too, through `IComparisonGuard`. `IElementKind.GetPlace` makes new attributes and columns come in the order of the project. A text counts as a row when it has enough commas between parentheses, whatever is around them: a range and an array of rows are texts too. `OperationOrdering.AddPlaceRules` adds new columns in the order of the project, but a generated column after those that it reads.

`TypeConversion.LossOf` is the condition for the data: precise for a column of an enumeration or of an array of it. Inside another type, a value that may not fit blocks as soon as the column has values. An enumeration that becomes a `text` loses nothing.

**Look for values everywhere.** The rows of a table can be the values of a column in another table. `TypeNames.FindColumns` goes through them, for a type and for a column that goes. A condition that only reads the table itself lets data disappear without a word.

`EnumKind` refuses to replace without the option `replaceEnums` (PGDT4014). A composite type is only replaced when a column uses it and the type of an attribute changes: PostgreSQL accepts to add and to drop attributes at any time. `DomainKind` replaces for another type or collation, and `ADD CONSTRAINT` when an array or a composite type contains the domain, which PostgreSQL refuses.

## New values of an enumeration

They are in the phase `First` ([deployment.md](../deployment.md#order)). In a trial there is no commit, so the first use of the value fails with `55P04`. `DeploymentExecutor` turns this into a warning, PGDT4015.

## For the next steps

- Step 13: views have a row type too. Give `ViewKind` a `TakenName` with `IsReference`, and describe it in `ProjectCatalog`.
- Step 14: `CANONICAL` of a range, and the functions of the project in `ProjectCatalog.FindRoutines`. A routine that uses a replaced type has to be made again.
- Step 14: `RenameConstructors` is there because the constructors of a range keep its old name. Signatures of routines must follow a renamed type.

## Tests

`TypeOracleTests` compares what PGDT and the servers accept. The convergence cases start with `type-`, and the mutations with `enum`, `composite`, `range`, `domain` and `type`. `TypeTests` has what happens to the values, the refusal and the trial.
