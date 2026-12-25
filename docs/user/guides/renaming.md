# Rename an object

A script only says what an object is now. If you change a name in a script and nothing else, PGDT sees an object to drop and another one to create, and the data is lost. A [refactorlog](../reference/refactorlog.md) tells PGDT that it is the same object.

## Rename

```
pgdt refactor rename --project Shop.pgproj --element app.orders --to purchases
```

```
tables/orders.sql: changes: 3.
tables/order_lines.sql: changes: 1.
Recorded in Shop.refactorlog.json:
  2026-05-04T09:30:00Z table:app.orders -> app.purchases
  2026-05-04T09:30:00Z constraint:app.purchases.orders_pkey -> app.purchases.purchases_pkey
```

The command does two things:

1. **It changes the scripts**: the object itself and everything that uses it, such as foreign keys, types, expressions and comments on it. The rest of your files stays as you wrote it, and the names of the files do not change.
2. **It records the rename** in the refactorlog. Commit this file with the scripts. The command makes it when the project has none; `dotnet new pgdt-refactorlog -n <name>` makes another one.

It also records the names that PostgreSQL makes from the old one, such as `orders_pkey`. A database keeps them after a rename, and your project now gives others.

PGDT compiles the project with its changes, and only keeps them when the structure is the same with the new name. Otherwise it changes nothing, and says why ([PGDT3017](../diagnostics/PGDT3017.md)).

In [an editor](../ide/editor.md#rename), use Rename on the name: it does the same.

## What to look at yourself

PGDT lists the places that still have the old name and that it cannot check ([PGDT3018](../diagnostics/PGDT3018.md)): comments, texts between quotes, and the scripts that run before or after the deployment. Texts are only changed where PostgreSQL reads a name in them, as in `nextval('app.numbers')`.

In the body of a function:

- in `sql`, the names are changed as in a view, unless the body is an `E'...'` string with backslashes;
- in `plpgsql`, only the types of the variables are changed, such as `app.orders` or `app.orders.id%TYPE` after `DECLARE`;
- all the rest of a body in `plpgsql` or in another language stays, `NEW.name` in the function of a trigger included. PGDT shows the places. Change them before you deploy: PostgreSQL does not check these names, and the function fails when someone calls it.

A deployment then replaces the function: PostgreSQL renames what it knows, and a body is only a text for it.

The code of your applications does not know the new name either. A view with the old name can help until all of them have changed.

## Names of other things

| To rename | Write |
|---|---|
| A schema | `--element schema:app --to shop` |
| A column | `--element app.orders.total --to amount` |
| A value of an enumeration | `--element app.status.new --to open` |
| To another schema | `--element app.orders --to sales.orders` |
| A name with upper case or a space | `--to '"Order lines"'` |

The schema can be left out for what is in the search path of the project. When several things have the name, PGDT asks you to add the kind, as in `table:app.orders`.

For another name and another schema, do one after the other.

## You already changed the scripts

`--no-propagate` only records the rename:

```
pgdt refactor rename --project Shop.pgproj --element app.orders --to purchases --no-propagate
```

The names that PostgreSQL makes are not recorded then. The constraints and indexes that have one are created again, which does not lose data. Write the names of your constraints to avoid it. The sequence of a `serial` column follows its column, and keeps its value.

## Deploy

`pgdt report` shows a rename as one:

```
The table app.orders has the new name app.purchases.
```

Renames run before the other changes. Pre-deployment scripts run before them, and use the old names.

## Remove old operations

An operation does nothing in a database that has the new name, so you can keep them all. When every database has the new names, you can remove the old ones:

```
pgdt refactor prune --project Shop.pgproj --before 2026-01-01
```

PGDT shows them and asks before it removes them. A database that is older than an operation that you remove loses the data of the object.
