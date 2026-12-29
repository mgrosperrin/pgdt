# Getting started

In about 15 minutes, you create a database project, deploy it to a local PostgreSQL, change it, and see how PGDT protects the data. The result is the sample [`samples/shop`](../../samples/shop).

> PGDT is not published on nuget.org yet. Until then, [build the packages yourself](../agents/sdk-and-package.md#try-the-sdk).

You already have a database? [Start from it](guides/existing-database.md) instead.

## Before you start

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download), and Docker for the database of this page. Any PostgreSQL from 15 to 19 works too.

```
dotnet new install PGDT.Templates
dotnet tool install --global PGDT.Tool
```

## 1. Create a project

```
dotnet new pgdt-project -n Shop
cd Shop
```

`Shop.pgproj` says for which version of PostgreSQL you write:

```xml
<Project Sdk="PGDT.Sdk/0.1.0-dev">

  <PropertyGroup>
    <PostgresVersion>18</PostgresVersion>
  </PropertyGroup>

</Project>
```

## 2. Describe the database

A project says what the database must be, not how to change it. Every `.sql` file of the folder belongs to the project, wherever it is, and their order does not matter. Create four files.

`schemas/sales.sql`:

```sql
CREATE SCHEMA sales;
```

`tables/customers.sql`:

```sql
CREATE TABLE sales.customers (
    id bigint GENERATED ALWAYS AS IDENTITY,
    name text NOT NULL,
    email text NOT NULL,
    CONSTRAINT customers_pkey PRIMARY KEY (id),
    CONSTRAINT customers_email_key UNIQUE (email)
);
```

`tables/orders.sql`:

```sql
CREATE TABLE sales.orders (
    id bigint GENERATED ALWAYS AS IDENTITY,
    customer_id bigint NOT NULL,
    total numeric(12, 2) NOT NULL,
    placed_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT orders_pkey PRIMARY KEY (id),
    CONSTRAINT orders_customer_id_fkey FOREIGN KEY (customer_id) REFERENCES sales.customers (id)
);

CREATE INDEX orders_customer_id_idx ON sales.orders (customer_id);
```

`views/customer_totals.sql`:

```sql
CREATE VIEW sales.customer_totals AS
SELECT c.id, c.name, sum(o.total) AS total
FROM sales.customers c
JOIN sales.orders o ON o.customer_id = c.id
GROUP BY c.id, c.name;
```

`dotnet new list pgdt` shows a template for each kind of object, and [VS Code](ide/vscode.md) has them too.

## 3. Build

```
dotnet build
```

PGDT checks everything without a database. Try it: write `o.amount` instead of `o.total` in the view, and build again. The error names the file, the line and the column. Each code has [a page](diagnostics/index.md) that explains it. Undo this change.

The result is a package, `bin/Debug/Shop.pgpac`: this file is what you deploy.

## 4. Publish

Start a database, and give its password to `pgdt` in a variable:

```
docker run -d --name shop -e POSTGRES_PASSWORD=local -e POSTGRES_DB=shop -p 5432:5432 postgres:18
export PGPASSWORD=local
docker logs --follow shop
```

With PowerShell, the second line is `$env:PGPASSWORD = "local"`. The database is ready when it says `database system is ready to accept connections` for the second time: press Ctrl+C. Then:

```
pgdt publish --source bin/Debug/Shop.pgpac --target "Host=localhost;Database=shop;Username=postgres"
```

```
1/6 Create the schema sales
2/6 Create the table sales.customers
3/6 Create the table sales.orders
4/6 Create the index sales.orders.orders_customer_id_idx
5/6 Create the view sales.customer_totals
6/6 Create the constraint sales.orders.orders_customer_id_fkey
Done. Steps: 6.
```

Run it again: there is nothing to do.

## 5. Change something

Add a column in `tables/customers.sql`, after `email`:

```sql
    phone text,
```

Do not write `ALTER TABLE`: change what the table is. Build, then ask what would happen:

```
dotnet build
pgdt report --source bin/Debug/Shop.pgpac --target "Host=localhost;Database=shop;Username=postgres"
```

```
Steps: 1. To create: 1. To change: 0. To replace: 0. To rename: 0. To drop: 0.

Steps
  1. Add the column sales.customers.phone
```

Someone who must read the SQL first can have it with `pgdt script`. Write it out of the project, which takes every `.sql` file of its folder:

```
pgdt script --source bin/Debug/Shop.pgpac --target "Host=localhost;Database=shop;Username=postgres" --output-file ../change.sql
```

Then publish as before.

## 6. See what protects the data

Put a value in the new column, so that there is something to lose:

```
docker exec shop psql -U postgres -d shop -c "INSERT INTO sales.customers (name, email, phone) VALUES ('Ada', 'ada@example.com', '1')"
```

Then remove the line `phone text,`, build and publish:

```
pgdt: error PGDT4002: This step would destroy data: Drop the column sales.customers.phone. The values of the column sales.customers.phone are lost. Nothing was changed. Save the data in a pre-deployment script, or set blockOnPossibleDataLoss to false.
```

Nothing changed in the database. When you really want to lose this column, add `--block-on-possible-data-loss=false`. And when you want another name for something, [rename it](guides/renaming.md): its data stays.

## Clean up

```
docker rm --force shop
```

## Next

- [Start from an existing database](guides/existing-database.md)
- [Deploy to a database](guides/deploying.md), and from [GitHub Actions](guides/ci-github-actions.md) or [Azure Pipelines](guides/ci-azure-pipelines.md)
- [Write definition scripts](guides/writing-definition-scripts.md)
- [Other samples](../../samples/README.md)
- [Questions that people ask](faq.md)
