# Comparison

`PGDT.Comparison` compares two Models, wherever they come from. `ModelComparer.Compare` is the entry point; `ComparisonReport` writes the result as text, Markdown or JSON. The comparison of one element is in Core (`ElementComparer`), so that kinds can be tested without this project.

## Matching

Elements match by id. A rename map gives the id that an element of the Target has in the Source; references and children follow by themselves. What has no match is a `Create` or a `Drop`, always computed: options filter it, nothing skips it.

Some elements without a match are not Differences:

| Element | Why |
|---|---|
| Provided by a referenced Package | Its own Package deploys it (ADR 0011). It goes to `ProvidedByReference`, equal or not |
| Implied by an element that is itself new | The Difference about that element says enough |
| `IElementKind.IsInNewDatabase` (`public`, `plpgsql`), only in the Target | A project does not have to say it |
| The same, only in the Source, when `isTargetProject` | See below |

**`isTargetProject`** is for a database compared with a Package, which shows what someone changed by hand. A database has a value for everything, and a project does not: an unmanaged property that the Target does not have is then equal. Between two Packages the flag is off, because a value that a new version adds is worth showing.

## Compare a property

In this order, until something decides:

1. `NotCompared`, or an option that ignores the property: no Difference.
2. The kind or facet, when it implements `IPropertyComparer` and does not return `null`.
3. Equal values. An unmanaged property that the Source does not have. `IgnoreCase` and `UnorderedSet` do what they say.
4. The `IPropertyNormalizer` for the `PropertyComparison` of the property.

| `PropertyComparison` | Normalizer | Decides |
|---|---|---|
| `TypeName` | `TypeNameNormalizer` | `int4` is `integer`, `timestamptz` is `timestamp with time zone`, `integer ARRAY` is `integer[]`. The names of user types are compared as written: resolve them before |
| `Expression` | `ExpressionNormalizer` | Compares the parse trees (`SqlTree`), so layout, parentheses, and the case of key words do not count. Different trees are *Unverifiable*, never different |

**Unverifiable** is an honest answer, not an error: the property leaves the Difference, goes to `ModelComparison.Unverifiable`, and gives PGDT5001. A kind that knows more should say more. In its `IPropertyComparer`, call `ExpressionNormalizer.Compare(source, target, castsAreTransparent: true)` where PostgreSQL adds casts by itself, such as in a default value of a known type.

To add a rule for every expression, change `SqlTree` and add a case to `NormalizerTests`. To add a sort of property, add a value to `PropertyComparison` and a normalizer to `ModelComparer.Normalizers`.

## Difference ids

`DifferenceId` hashes the kind of change, the element and the normalized values. The Difference viewer and saved choices rely on it: a change of the formula is a breaking change. A unit test has the expected ids.

## Options

`ComparisonOptions` has the general ones. A kind adds one to ignore some of its properties with `OptionDefinition.Ignore(name, description, properties)`, in its own assembly. `pgdt compare` finds every option of scope `Comparison`, so it has the flag without a change.

## Risks

A kind says what can go wrong with a Difference through `IRiskAssessor`, for reports. The operations of the plan have their own, more precise.

## Convergence

`tests/PGDT.Convergence.Tests` proves that the compiler and the reader give the same Model. For each case and each version of PostgreSQL, it compiles the scripts, runs the statements as written in the order of dependencies, reads the database, and compares in both directions. It expects no Difference and no Diagnostic: an Unverifiable property is a failure too.

**Each element kind adds cases**: a folder in `Cases` with one or more `.sql` files. There is no code to write.

- Write what people write, not what PostgreSQL prints: aliases of types, defaults left out, odd names, comments, options in another order.
- Put a dependency after what needs it, to prove that the order of the files does not count.
- Statements that only complete an element (`COMMENT`, `ALTER`) run last, in the order of the files.
- End the name of the folder with `-pg17` when the syntax needs PostgreSQL 17.
- All the extensions that PGDT knows are referenced.

The run writes `artifacts/convergence-report.md`; CI shows it in the summary of each integration job.
