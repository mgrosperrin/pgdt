# Concepts

## Model and elements

PGDT reads your scripts, or a live database, and turns them into a **Model**: the description of the whole structure, without any data. Two Models can then be compared, whatever they come from.

A Model is made of **elements**. An element is one database object, such as a table or a function, or one part of an object, such as a column. Each has:

- **an id**: its kind and its name, for example `table:app.orders` or `column:app.orders.id`. Functions and procedures also have the types of their arguments, because PostgreSQL accepts several with the same name: `function:app.add(integer, integer)`;
- **properties**, such as the type of a column;
- **dependencies**: the other elements it needs. PGDT uses them to create and drop objects in the right order.

The order of your files, and of the statements inside them, does not matter.

Some elements come without being asked for. A `serial` column brings a sequence, and a table brings a type. PGDT knows them, and never tries to create or drop them alone.

## Names

Names follow the rules of PostgreSQL. `Orders` and `orders` are the same name, `"Orders"` is another one. PostgreSQL cuts names longer than 63 bytes without an error; PGDT reports them instead ([PGDT2001](diagnostics/PGDT2001.md)).

## Diagnostics

A **Diagnostic** is what PGDT has to say about your project: a code, a severity, a message, and the place in your files. The code never changes, and has [its own page](diagnostics/index.md).

| Severity | Effect |
|---|---|
| `error` | The command fails |
| `warning` | The command continues. Your project can turn warnings into errors, all of them or some codes |
| `info` | For information |

Your project can hide warnings and information by code. An error cannot be hidden.
