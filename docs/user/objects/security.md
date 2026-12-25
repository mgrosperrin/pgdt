# Owners, privileges and policies

```sql
ALTER { SCHEMA | TABLE | VIEW | MATERIALIZED VIEW | SEQUENCE | TYPE | DOMAIN | FUNCTION | PROCEDURE | ROUTINE } name OWNER TO role;

GRANT { privilege [, ...] | ALL } ON [ TABLE | SEQUENCE | SCHEMA | FUNCTION | PROCEDURE | ROUTINE | TYPE | DOMAIN ] name [, ...]
  TO { role | PUBLIC } [, ...] [ WITH GRANT OPTION ];
GRANT { SELECT | INSERT | UPDATE | REFERENCES } ( column [, ...] ) ON table TO ...;
REVOKE { privilege [, ...] | ALL } ON ... FROM { role | PUBLIC } [, ...];

ALTER DEFAULT PRIVILEGES FOR ROLE role [, ...] [ IN SCHEMA schema [, ...] ]
  { GRANT ... ON TABLES TO ... | REVOKE ... ON FUNCTIONS FROM ... };

ALTER TABLE table { ENABLE | DISABLE | FORCE | NO FORCE } ROW LEVEL SECURITY;
CREATE POLICY name ON table
  [ AS RESTRICTIVE ] [ FOR { ALL | SELECT | INSERT | UPDATE | DELETE } ] [ TO { role | PUBLIC } [, ...] ]
  [ USING ( condition ) ] [ WITH CHECK ( condition ) ];
COMMENT ON POLICY name ON table IS 'text';
```

These statements can be in any file of the project, in any order. The object that they name must be one of the project, `public` included: write `CREATE SCHEMA public;` before you give or take a privilege on it.

## Roles

Roles belong to the server, and not to a database. PGDT never creates a role, never changes one, and never says who is a member of what: `CREATE ROLE` and `GRANT role TO role` are refused ([PGDT1009](../diagnostics/PGDT1009.md)). **The project declares the roles that it names**, in the [project file](../reference/project-file.md#roles):

```xml
<RoleReference Include="app_owner" />
<RoleReference Include="app_reader" />
```

A name that the project does not declare is an error ([PGDT2072](../diagnostics/PGDT2072.md)): it is often a spelling mistake. `PUBLIC` and the roles of PostgreSQL, such as `pg_monitor`, need no declaration. `CURRENT_USER` and `SESSION_USER` are refused, because they depend on who deploys ([PGDT1018](../diagnostics/PGDT1018.md)).

A deployment checks that the roles exist before its first step ([PGDT4009](../diagnostics/PGDT4009.md)).

## What a project does not say stays

A project does not have to say who owns an object, nor who can use it. What it does not say, PGDT does not look at:

- without `OWNER TO`, whoever owns the object keeps it;
- a privilege that no `GRANT` and no `REVOKE` of the project names stays as it is in each database.

So an administrator can give more privileges in one environment, and a deployment does not take them back. **To take a privilege, say it**: `REVOKE DELETE ON app.customer FROM app_reader;`.

To make the project say everything, use the option `dropPrivilegesNotInSource` in the [publish profile](../reference/publish-profile.md). Each privilege that the project does not give is then taken, also when it comes from another role, and `REVOKE ... CASCADE` takes what this role gave to others. What the default privileges of the owner explain can stay, when the project has them. Look at the [report](../guides/deploying.md) first.

Two other options leave all this out: `ignoreOwner` and `ignorePrivileges`.

## Owners

- A schema can also have its owner in `CREATE SCHEMA ... AUTHORIZATION`.
- `ALTER TABLE` works for a view, a materialized view and a sequence too, and `ALTER TYPE` for a domain, as in PostgreSQL.
- The sequence of a column always has the owner of the table ([PGDT2073](../diagnostics/PGDT2073.md)).
- Partitions do not have the owner of their table: say it for each of them.
- To change an owner, the role that deploys must be a member of the new one.

## Privileges

`ALL` means all the privileges of this version of PostgreSQL. `MAINTAIN` needs PostgreSQL 17.

The order of the statements means nothing, so `GRANT ALL` followed by `REVOKE DELETE` is a conflict, and so is a `GRANT` with and without `WITH GRANT OPTION` for one role ([PGDT2004](../diagnostics/PGDT2004.md)). Name the privileges to give instead.

What PostgreSQL gives to every new object is not a difference: its owner can do everything, and `PUBLIC` can run a function and use a type. To change it, write for example `REVOKE EXECUTE ON FUNCTION app.f(int) FROM PUBLIC;`.

A privilege on a table is not one on its partitions: a query on the table does not need them.

PGDT gives a privilege as the owner of the object. A role that has it `WITH GRANT OPTION` can give it too, and PostgreSQL only lets this role take it back. To take such a privilege, PGDT becomes that role for one statement: the role that deploys must be a member of it, or a superuser. If not, the deployment stops and changes nothing.

## Default privileges

`ALTER DEFAULT PRIVILEGES` says what the new objects of a role give to others. It changes nothing for the objects that exist. `FOR ROLE` is necessary: without it, PostgreSQL takes the role that deploys ([PGDT1058](../diagnostics/PGDT1058.md)).

With `IN SCHEMA`, it can only give more than what is usual: there is nothing to `REVOKE` ([PGDT1060](../diagnostics/PGDT1060.md)).

A deployment sets the default privileges before it creates objects, so its new objects have them, if the role is the one that deploys. When a project also says something about one of these objects, this wins. An object that is dropped and created again gets back exactly what it had: PGDT takes what default privileges add, and gives what they leave out.

## Row level security

A policy says which rows a role sees and writes. It does nothing until the table has `ENABLE ROW LEVEL SECURITY` ([PGDT2074](../diagnostics/PGDT2074.md)). `dotnet new pgdt-policy` makes both.

Once it is enabled:

- **without any policy, nobody sees a row**, except the owner of the table, superusers and roles with `BYPASSRLS`;
- `FORCE ROW LEVEL SECURITY` is for the owner too;
- a role also needs the privilege on the table.

PGDT checks that:

- the tables, columns and functions of the conditions exist, as in a [view](views.md);
- `USING` and `WITH CHECK` are possible with the command ([PGDT1061](../diagnostics/PGDT1061.md));
- the policy does not read its own table, because each query would fail ([PGDT2075](../diagnostics/PGDT2075.md)).

The conditions are compared by their meaning, like the query of a view.

## Changes

| Change | What a deployment does |
|---|---|
| Owner | `ALTER ... OWNER TO`, before the privileges of the object |
| Privilege | One `GRANT` or `REVOKE` for each role and object, with only what changes |
| Object that is dropped and created again | It has the owner and the privileges of the project, and those of the old one that the project does not say |
| Default privileges | `ALTER DEFAULT PRIVILEGES`, before new objects |
| `ENABLE`, `FORCE` | `ALTER TABLE`, before the new policies |
| `ENABLE` or `FORCE` that the project does not have | `DISABLE` or `NO FORCE`: **all the rows are then visible** to who has the privilege. A project that creates a table says everything about its policies |
| Roles or condition of a policy | `ALTER POLICY` |
| Command, `RESTRICTIVE`, or a condition that goes | The policy is dropped, then created again |
| Policy that is not in the source | `DROP POLICY`, also when you do not drop the tables that are not in the source |
| Column or function that a policy uses, when it is changed or created again | The policy is dropped, then created again |
| [New name](../guides/renaming.md) of a policy, or of what it uses | `ALTER POLICY ... RENAME`. PostgreSQL follows the other names |

A deployment runs in a transaction, so nobody sees a table without its policies. With `transactionMode` `perBatch`, everything that shows or hides the rows of one table is still in one transaction: `ENABLE`, the policies, and the privileges on the table. With `none`, nothing protects you: a policy that is created again is missing for a moment, and when it is `RESTRICTIVE`, roles see rows that they must not see. Do not use `none` with policies.

## Not supported yet

- `GRANT` and `REVOKE` on `ALL TABLES IN SCHEMA`: it would only be for the tables of the day. Name them, or use default privileges ([PGDT1021](../diagnostics/PGDT1021.md)).
- `GRANTED BY`, `REVOKE GRANT OPTION FOR` and `REVOKE ... CASCADE` in a script.
- Privileges on databases, tablespaces, languages, parameters, large objects, foreign servers and foreign data wrappers.
- The owner of an extension, and what a database gives on the objects of an extension.
- `SECURITY LABEL`.
- A condition of a policy that is not a boolean, or that uses a function which returns several rows: the build accepts it, and the deployment fails without any change.
