---
status: accepted
---

# The body of a function keeps its text, and a deployment gives it what it needs

PostgreSQL stores two sorts of bodies. After `AS '...'`, it keeps the text as it is, checks a part of it when the function is created, and forgets what it found. After `RETURN` or `BEGIN ATOMIC`, it keeps what the names mean, and nothing of the text. The first sort is by far the most common one.

- **A text is compared character by character**, line endings apart. Reading it to compare its meaning would hide a change of a comment, and would be wrong as soon as something is not certain.
- **`RETURN` and `BEGIN ATOMIC` are compared by their meaning**, with the analysis of the queries of views ([ADR 0017](0017-columns-of-views-come-from-their-query.md)).
- **What a text uses is a soft dependency.** It gives an order, but nothing breaks when what it uses goes, because PostgreSQL does not know it either.
- **Severity follows the language.** A name that does not exist is an error in `sql`, because PostgreSQL refuses the function too, and only a warning in `plpgsql`, where the name can exist at the time of a call.
- **The deployment has an empty search path**, but PostgreSQL reads a text with the one of the session. An operation says which settings it needs, and only this operation runs with them.

This amends the contract of [ADR 0006](0006-element-kind-contract-and-vertical-slices.md):

| New | Why |
|---|---|
| `Operation.Settings` | A text with `customer` instead of `app.customer` can only be created with the search path of the project |
| `Operation.SettingsWhenEarly` | Two functions that call each other have no right order: the first one is created with `check_function_bodies = off`. Any other function of a project is checked by PostgreSQL. A body that comes from a database, with `pgdt extract`, is not: it was right there, but nothing says what it needs, and `pg_dump` does the same |
| `GetReattached(…, isBeside, …)`, `PropertyDifference.Leaves` and `Operation.Leaves` | A function whose result changes is dropped and created again. The default value of a column that calls it goes before and comes back after, so the table keeps its rows. For a type ([ADR 0015](0015-types-are-replaced-side-by-side.md)), the old version is still there: `isBeside` tells the two apart |
| `ExpansionContext.FindAll` | The columns of a view that reads a function come from this function, and several have its name |
| `ISignatureResolver.RenameInSignature` | The id of a function has the types of its arguments. When a type has another name, so has the function |
| `INameRewriter.ReadTexts` | To rename in the text of a function, one compares what it meant before and what it means after |

## Considered options

- **`check_function_bodies = off` for the whole deployment.** The order would not matter, and `pg_dump` does it. But a mistake that the build did not see would only come out when someone calls the function. The checks of PostgreSQL are free, and the deployment is one transaction.
- **Write the complete names in the text.** The function in the database would not have the text of the script any more, and every comparison would show it.
- **Errors for `plpgsql`.** Temporary tables, `EXECUTE` and blocks that never run make valid functions look wrong.

## Consequences

- A text with names without a schema works during the deployment, and then depends on the session that calls it. The documentation tells users to write the schema, or to give the function its own search path.
- A user script that runs `SET search_path` keeps it only until the next operation that has settings: `RESET` gives back the value of the session.
- A deployment has an empty search path when it adds a generated column or builds an index, and so has PostgreSQL itself since version 17 when it builds an index or refreshes a materialized view. A function that they call needs complete names, or its own search path. PGDT does not check it.
