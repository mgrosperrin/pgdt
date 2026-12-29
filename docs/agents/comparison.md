# Comparison

`PGDT.Comparison` compares two Models, wherever they come from. `ModelComparer.Compare` is the entry point; `ComparisonReport` writes the result as text, Markdown or JSON. The comparison of one element is in Core (`ElementComparer`), so that kinds can be tested without this project.

## Matching

Elements match by id. What has no match is a `Create` or a `Drop`, always computed: options filter it, nothing skips it.

Some elements without a match are not Differences:

| Element | Why |
|---|---|
| Provided by a Package that either side references | Its own Package deploys it (ADR 0011). It goes to `ProvidedByReference`, equal or not |
| Implied by an element that is itself new, and as this one makes it (`IElementKind.IsAsCreated`) | The Difference about that element says enough |
| `IElementKind.IsInNewDatabase` (`public`, `plpgsql`), only in the Target, when the Source is a project | A project does not have to say it |
| The same, only in the Source, when the Target is a project and `IElementKind.IsAsCreated` | See below |
| `IElementKind.CountsAlone` is `false` | It says what is usual, or the project does not have to say it: default privileges ([ADR 0020](../adr/0020-privileges-are-compared-entry-by-entry.md)) |

**`isSourceDatabase` and `isTargetDatabase`** tell what each side is. A database compared with a Package (`ComparisonContext.IsTargetProject`) shows what someone changed by hand. A database has a value for everything, and a project does not: an unmanaged property that the Target does not have is then equal. Between two Packages this rule is off, because a value that a new version adds is worth showing.

## Renames

[ADR 0016](../adr/0016-renames-come-first-and-one-at-a-time.md) has the reasons.

1. `RenameMatcher` reads the Refactorlog and finds the operations that the Target still needs. It works by level: schemas, then what is in them, then columns. An operation has the names of its time, so it follows the later renames of what contains it. A sequence that a column owns follows this column without an operation. `RenameTests` has the table of all cases.
2. `RenameOrdering` puts them in an order where each new name is free, in all sets of names.
3. `TargetRenames` applies them one by one with `ModelRenamer`, and keeps the Model before each one for the planner.
4. The Target that everything else sees, `ComparisonContext.Target`, has the new names. Never translate an id or a name after this point. `Difference.RenamedFrom` is only for people.

A rename alone is a Difference without a property. The parts that only follow, such as the columns of a renamed table, are not Differences.

## Compare a property

In this order, until something decides:

1. `NotCompared`, or an option that ignores the property: no Difference.
2. The kind or facet, when it implements `IPropertyComparer` and does not return `null`.
3. Equal values. An unmanaged property that the Source does not have. `IgnoreCase` and `UnorderedSet` do what they say.
4. The `IPropertyNormalizer` for the `PropertyComparison` of the property.

| `PropertyComparison` | Normalizer | Decides |
|---|---|---|
| `TypeName` | `TypeNameNormalizer` | `int4` is `integer`, `timestamptz` is `timestamp with time zone`, `integer ARRAY` is `integer[]`. The names of user types are compared as written: resolve them before |
| `Expression` | `ExpressionNormalizer` | Compares the parse trees (`SqlTree`), so layout, parentheses, and the case of key words do not count. Two trees are different when the same place has another column, function, operator or constant, or when an expression does not have the same columns, functions and number of constants: PostgreSQL never changes these. One place is enough, whatever the rest is. Any other change is *Unverifiable* |

**Unverifiable** is an honest answer, not an error: the property leaves the Difference, goes to `ModelComparison.Unverifiable`, and gives PGDT5001. A planner whose operation is harmless when nothing changed says so with `IElementPlanner.CanSetAgain`: a publish then sets the property again, such as a default value, and says why. A kind that knows more should say more. In its `IPropertyComparer`, give `ExpressionNormalizer.Compare` the types of the columns (`ColumnKind.TypesFor`): `AddedCasts` then brings both sides to one form. It finds the types that PostgreSQL chooses for each operator and function, writes them in the name, and removes the casts to these types. So `m > 5` and `m > (5)::numeric` are the same, and `n / 2` and `n::numeric / 2` are not. When it is not certain of the types, it keeps the casts, and the property is Unverifiable. `NormalizerTests.Only_the_casts_that_the_server_adds_are_ignored` compares it with a server on thousands of expressions: add your types there before you change a rule. Functions of projects and extensions are not known yet, so only a cast to `text` of a constant is ignored in their arguments.

`ConstantComparer` says whether two texts are the same value of a type: `'2020-1-1'` and `'2020-01-01 00:00:00'` for a `timestamp`. It returns null when only a database can tell, which makes the property Unverifiable: a wrong "not equal" would make a deployment change the same thing for ever, and a wrong "equal" would hide a change. Add the types that you meet there.

`SqlTree` has one label for each sort of constant, because PostgreSQL writes them in several ways: `Integer`, `Decimal` (`'-12.50'::numeric` is `-12.50`), `Boolean` and `Literal` for the texts.

To add a rule for every expression, change `SqlTree` and add a case to `NormalizerTests`. To add a sort of property, add a value to `PropertyComparison` and a normalizer to `ModelComparer.Normalizers`.

## Difference ids

`DifferenceId` hashes the kind of change, the element and the normalized values. The Difference viewer and saved choices rely on it: a change of the formula is a breaking change. A unit test has the expected ids.

## Options

`ComparisonOptions` has the general ones. A kind adds one to ignore some of its properties with `OptionDefinition.Ignore(name, description, properties)`, in its own assembly. `pgdt compare` finds every option of scope `Comparison`, so it has the flag without a change.

## Risks

A kind says what can go wrong with a Difference through `IRiskAssessor`, for reports. When two texts are the same and mean something else in the two databases, no Difference can say it: `IComparisonGuard` gives a Diagnostic, which goes to `ModelComparison.Problems` and stops a deployment when it is an error. The operations of the plan have their own, more precise.

## Convergence

`tests/PGDT.Convergence.Tests` proves that the compiler and the reader give the same Model. For each case and each version of PostgreSQL, it compiles the scripts, runs the statements as written in the order of dependencies, reads the database, and compares in both directions. It expects no Difference and no Diagnostic: an Unverifiable property is a failure too.

It also publishes each project, as `pgdt publish` does but with an empty `search_path`: into an empty database, and over an earlier version of itself. The comparison must then be empty, and a second publish must have nothing to do.

**Each element kind adds cases**: a folder in `Cases` with one or more `.sql` files, and a folder in `Mutations` for each change, with the project `before` and `after`. There is no code to write.

- Write what people write, not what PostgreSQL prints: aliases of types, defaults left out, odd names, comments, options in another order.
- Put a dependency after what needs it, to prove that the order of the files does not count.
- Statements that only complete an element (`COMMENT`, `ALTER`) run last, in the order of the files.
- A mutation drops what `after` does not have, even with data.
- End the name of the folder with `-pg17` when the syntax needs PostgreSQL 17.
- All the extensions that PGDT knows are referenced.
- `unmanaged.txt` lists the unmanaged properties that the scripts do not say, one per line, such as `extension:citext version`. No comparison sees them, so the harness checks that there is no other: a compiler that loses a property would add one.

The run writes `artifacts/convergence-report.md`; CI shows it in the summary of each integration job.
