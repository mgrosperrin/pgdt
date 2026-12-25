# Sequences and tables

Code: `src/PGDT.Elements/Sequences`, `Tables` and `Expressions`. For users: [sequences.md](../../user/objects/sequences.md), [tables.md](../../user/objects/tables.md). Constraints have [their own page](constraint.md).

## Decisions

- **Only what is not the default is stored** for a sequence. The default limits and the first value depend on the type and the direction: `SequenceOptions` is the only place that knows them. The options of an identity column are the same thing, as a list of texts.
- **The sequence of an identity column is not an element.** PostgreSQL ties it to the column (`deptype = 'i'`), and `sequences.sql` leaves it out.
- **The sequence of a `serial` column is an element like any other.** `TableKind` brings it as an implicit element, so that it gets a name after all the others, and `SequenceKind.Resolve` then clears `ImpliedBy`: the column needs the sequence before the sequence can belong to the column, which an implicit element cannot say.
- **`OWNED BY` is an automatic and breakable dependency.** The plan attaches a sequence in the phase `Late`, and separates it from a column in `Early`, so that a column that goes does not take a sequence that stays.
- **The planner forgets what goes by itself**: the target of an automatic dependency that is dropped takes its dependents (`DeploymentPlanner.ForgetCarried`). A change that `BreaksDependents` spares them.
- **A type is stored as PostgreSQL writes it**, `character varying(20)`, with the schema of a type that is not in `pg_catalog`.
- **An array and a single value have no conversion**: the change empties the column, and is guarded as the loss of its values. A pre-deployment script can do better.
- **A default value that nobody can compare is set again** (`CanSetAgain`). A generated expression is not, because it writes the whole table.
- **A sequence of something that is not read**, such as a partitioned table, is not read either: dropping it would break its owner.
- **A conversion that can lose data is guarded by a condition**, and not refused when planning. Without a cast in `pg_cast`, it goes through `text`, which always exists.
- **`DROP IDENTITY` is in `Early`**: it frees the name of its sequence, which a new `serial` can take.

## Expressions

`ExpressionResolver` gives each name its schema, as PostgreSQL does when it stores an expression, and records the dependencies. Use it for every expression: it handles functions, types, operators, collations, columns, `'x'::regclass` and `nextval('x')`.

- A type of PostgreSQL comes before a table of the same name, such as `date`. A sequence is not a type.
- **An operator or a function of an extension is chosen by the types of its operands**, with the rules of PostgreSQL (`CallTypes`, after `func_select_candidate`): `=` between two `citext` becomes `OPERATOR(public.=)`, and between `citext` and `text` it stays the one of PostgreSQL. `Operands` rewrites `IN`, `LIKE`, `BETWEEN` and rows, which cannot name an operator, in the form that PostgreSQL stores; the forms that have no such equivalent give PGDT2030. When a type is unknown, the operator of the extension wins: PostgreSQL then refuses a wrong choice, where the other choice could compare in another way without a word. `ExpressionTests` compares what the server stores with and without a search path: add each new form there.
- The reader works with an empty `search_path`, so `pg_get_expr` writes every schema except `pg_catalog`.
- **Casts that PostgreSQL adds do not count** (`AddedCasts` in [comparison.md](../comparison.md)). For a default value or a generated column, neither does a conversion to the type of the column at the root.
- A text in a default value is read as a value of the type of the column: `DEFAULT '7'` on an `integer` is stored as `7`. `ColumnKind.Compare` adds the cast on both sides.
- `'-12.50'::numeric` and `'3000000000'::bigint` are how PostgreSQL writes numbers that it does not read as `integer`: `SqlTree` makes both the same.
- When the type of the column changes too, a default value that nobody can compare is different: the plan sets it again anyway.
- **`DEFAULT NULL` is no default value**, on both sides. PostgreSQL stores it when the constant has another type than the column. With a domain, it stays: it hides the default value of the domain.
- `DEFAULT` accepts only simple expressions without parentheses: write it with `ColumnKind.DefaultOf`.

## Copies (`LIKE`)

`TableTemplate` is `transformTableLikeClause` and `expandTableLikeClause` of PostgreSQL. `TableKind` is an [`ITemplateExpander`](../extension-points.md#add-an-element-kind): the binder keeps each clause as a text, and the copies are made once all the elements have their names, a template before its copies.

- A check keeps its name, also a generated one. A key gets a new one, because its index does.
- The copy of a `serial` column has the default value and not the sequence: `ColumnKind.SerialColumn` says which column to look for.
- An expression loses the name of the template: `t.a > 0` becomes `a > 0`.
- Comments are copied last, because another file can have them.
- Indexes and exclusion constraints follow `INCLUDING INDEXES`, with a new name, and the comments of indexes follow `INCLUDING COMMENTS`.

## Generated names

`GeneratedName` is `makeObjectName` and `ChooseRelationName` of PostgreSQL: the longest of the two parts loses bytes until all fits in 63, without cutting a character, then a number follows the label. PostgreSQL looks at what exists when the statement runs. PGDT looks at the whole project, so that the order of the files does not count.

PostgreSQL chooses the names of all the `serial` columns of a statement before it creates the first sequence. It then refuses a table with two columns that give the same name after truncation. PGDT gives a number to the second one, and creates the sequences itself, so it accepts such a table.

## Versions

| Since | What |
|---|---|
| 17 | `ALTER COLUMN ... SET EXPRESSION` |
| 18 | `VIRTUAL` generated columns, and `NOT NULL` as a constraint with a name. See [constraint.md](constraint.md#not-null) |

## Tests

`TableOracleTests` compares about 90 scripts with the servers. The cases of the convergence harness start with `sequence` and `column`; a script that PostgreSQL cannot run in one statement per object, such as a sequence and a default value that need each other, can only be a mutation.
