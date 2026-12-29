---
status: accepted
---

# A type that cannot change is replaced next to the old one

PostgreSQL cannot remove a value from an enumeration, change the type under a domain, or change a range. The planner knew one way to change such an element: drop it and create it again, with all that depends on it. For a type, this means dropping the columns that use it, and their data. A type is therefore replaced side by side: the old version gets another name, the new one is created, the columns are converted, and the old one is dropped.

This amends the contract of [ADR 0006](0006-element-kind-contract-and-vertical-slices.md):

- **`IElementPlanner.MustReplace`** says that a difference cannot be made in place. **`SetAside`** then gives the operations that free the name, and the element as it is after them (`ReplacedElement`). The planner creates the new version, and drops the old one last.
- **`ReplacedElement.Transitional` and `Completion`** are for a type whose values PostgreSQL only converts by their place. The new composite type first has the attributes of the old one in the same order, the columns move to it, then the attributes change. `ROW(...)` attribute by attribute only works for a column of the type itself, not in an array, a domain or another type.
- **`Operation.Reattaches`** marks the operation after which a dependent only uses the new version. What follows, such as a default value with the new attributes, waits for the `Completion`.
- **`IComparisonGuard`** and **`IElementKind.GetPlace`** are for the order of attributes and columns, which PostgreSQL never changes. PGDT adds new ones in the order of the project, and refuses an expression that gives values to places when these are not the same on both sides. Writing the expression again in the order of the database was the other way: a value without a type, such as the text `'(1,2)'`, can be a row or not, and a wrong guess exchanges values without a word.
- **`Operation.JoinsNext`** keeps a replacement in one transaction in every mode that has some: a deployment that stops in the middle leaves two versions, and the next one could not go on from there.
- **`Operation.DataLossTables`** is a list: the rows of a table can also be the values of columns of other tables.
- **`GetReattached`** tells which properties of a dependent can go from the old version to the new one, such as the type of a column. The planner plans them as if they had changed. Any other dependent is dropped and created again, as before. Since [ADR 0019](0019-function-bodies-keep-their-text.md), `isBeside` says whether the old version is still there.
- **`OperationPhase.First`** is for what must be committed before anything else can use it: a new value of an enumeration. These operations run in their own transaction, before the pre-deployment scripts. They stay if the rest fails, so they must do no harm alone.
- **`Operation.Refusal`** is a Diagnostic for an operation that is possible but that nobody asked for. The plan then has errors, and the report still shows what would happen.
- **`TakenName.IsReference`** is for a name that means the element itself in another set of names: the table `customer` is also the type of its rows. The symbols of the compiler find the table under it.
- **`ElementTarget.Kind`** limits a statement to one kind: `COMMENT ON DOMAIN` is for a domain only, where `COMMENT ON TYPE` accepts them all.
- **`CatalogAnswer.Extensions`** tells which extension brings a name, so that an element depends on the extension that it uses. The alphabetical order of the kinds hid that this dependency was missing.

## Considered options

- **Drop and create, with the data saved in a temporary table.** It has to know everything about each table, and foreign keys make it worse.
- **Change `pg_enum` directly.** It works in some cases, corrupts indexes in others, and needs a superuser.
- **`NonTransactional` for the new values.** It cuts the deployment in the middle: the changes before the new value would stay when the ones after fail.
- **Elements for arrays and multiranges**, as the plan of step 12 said. They have nothing of their own to compare or deploy, and each would be a line in every list. `ProjectCatalog` describes them from the type instead.

## Consequences

- A replacement rewrites the tables. For enumerations, a user must ask for it with `replaceEnums`.
- A value goes through its text. An old value and a new one with the same text are the same value. The attributes that a composite type loses go after the conversion, with their own guard.
- The new version belongs to the role that deploys, and starts without rights. Steps 15 and 16 give them back.
- During the deployment, `name_pgdt` exists next to `name`. The constructors of a range keep the name of the type when it is renamed, so they are renamed too.
- A sequence cannot have the name of a type, although PostgreSQL accepts it when the sequence comes first.
