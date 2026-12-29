# Questions that people ask

## Is it a migration tool?

It replaces one for the structure of a database. You write what the database must be, and PGDT finds the statements to get there from any state. For data, you write [your own scripts](guides/deploying.md#your-own-scripts), which run before or after.

## Does it write something in my database?

Only what your project has. There is no table of versions, no schema and no extension of PGDT. What happened to the database before does not matter: PGDT reads its structure each time.

## Can it destroy data?

Not unless you accept it. When a step would lose rows or values that exist, the deployment stops before its first change ([PGDT4002](diagnostics/PGDT4002.md)). What only the target has stays, and the report lists it.

## The build says that my generated script is wrong

A project takes every `.sql` file of its folder. Write the result of `pgdt script` somewhere else, or [exclude the file](reference/project-file.md).

## Why can I not write ALTER TABLE?

A script describes a final state, so that one file says what a table is. Change its `CREATE TABLE`: the deployment writes the `ALTER TABLE`.

## Do I need a database to build?

No. PGDT has the [catalogs](guides/extensions-and-catalogs.md) of PostgreSQL 15 to 19 and of common extensions.

## PGDT finds a difference that comes back after each deployment

This is a bug, and the most important kind for us. [Report it](https://github.com/mgrosperrin/pgdt/issues/new/choose) with the definition of the object. Until then, leave the object out with [`--exclude-objects`](guides/comparing.md#choose-what-to-compare).

## Can several projects share a database?

Yes. See [a shell and its plugins](guides/shell-and-plugins.md) when they use each other, and [`--include-schemas`](guides/comparing.md#choose-what-to-compare) when they do not.

## Does it work with Azure, Amazon or Google?

With any PostgreSQL from 15 to 19 where you can connect. PGDT needs no superuser, except for what PostgreSQL itself reserves to one. [Microsoft Entra ID](guides/connecting.md#microsoft-entra-id) works, and a token of another cloud works as a password.

## Can I use SQL Server projects?

No. PGDT is inspired by SQL Server Data Tools, but the SQL, the packages and the project files are different.

## What does it send?

[Nothing](guides/installing.md#what-it-sends).
