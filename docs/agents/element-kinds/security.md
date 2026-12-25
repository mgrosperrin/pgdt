# Owners, privileges and policies

Code: `src/PGDT.Elements/Security`. For users: [security.md](../../user/objects/security.md). Read [ADR 0004](../../adr/0004-roles-are-external-references.md) and [ADR 0020](../../adr/0020-privileges-are-compared-entry-by-entry.md) first.

## The pieces

| Piece | What it is |
|---|---|
| `SecuredKind` | The table of the kinds: the words of `ALTER ... OWNER TO` and `GRANT`, and the privileges. **A new kind with an owner or privileges only needs a line here**, and its catalog in `owners.sql` and `privileges.sql` |
| `OwnerFacet` | The property `owner` of every kind with an owner |
| `PrivilegeFacet`, `PrivilegePlan` | The property `privileges`, columns included |
| `AccessList` | The entries of a map, and the changes from one list to another |
| `DefaultPrivilegesKind` | `default-privileges:app.tables(app_owner)`: the schema, the type of objects, and the role as the signature |
| `RowSecurityFacet` | `ENABLE` and `FORCE` of a table |
| `PolicyKind`, `PolicyCondition`, `PolicyResolver` | Policies, which are children of their table |
| `RoleNames` | Reads a role: PGDT1018 and PGDT2072 |

## Decisions

- **`public` in a map means every role.** PostgreSQL refuses a role with this name.
- **The owner is not in the map.** `AccessList.WithOwner` removes the entries of a role that becomes the owner, on both sides: PostgreSQL moves the privileges of the old owner to the new one.
- **The owner comes before the privileges**, because `ALTER ... OWNER TO` changes the list. In a script, the order does not matter.
- **A new object gets all the entries that the project says**, even usual ones: default privileges of the target can say something else.
- **`REVOKE` on a table also takes the privilege on its columns.** `PrivilegePlan.GiveAgain` gives back those that must stay. Operations about columns come in the phase `Late`.
- **Who gave a privilege** is in `PrivilegeFacet.Grantors`, for a database and only when it is not the owner alone. `REVOKE` only takes what the role that runs it gave, so `TakeFromOthers` becomes the grantor with `set_config('role', ...)`, from the last role of a chain to the first.
- **Default privileges and a new object.** Nobody knows which role deploys, so `CorrectDefaults` corrects what the default privileges of any role could do. The statements that are not needed change nothing.
- **`GRANT ALL ON x`** can name a table or a sequence: the binder writes the privileges of both and an entry `ALL`, and `Resolve` keeps those of the kind.
- **Order between tables and rows**: see `Operation.Protects`. A new operation that shows or hides rows must have it.
- **`CASCADE` only with `dropPrivilegesNotInSource`.** Otherwise the server refuses, and nobody loses something without a word.
- **A condition is read as `SELECT FROM table WHERE condition`**, so the resolution, the comparison and the renames are those of queries ([view.md](view.md)). `PolicyCondition.TableOf` tells the table of the policy from what a query inside reads.
- **Order of policies**: `DROP POLICY` in the phase `Early`, `ALTER POLICY` in `Main`, `CREATE POLICY` in `Late`. An old condition must go before the column that it uses, and a new one can need any object. The dependencies are breakable, so two tables can have policies that read each other.
- **A condition that goes** needs a new policy: `ALTER POLICY` cannot remove one.

## Traps

- `aclexplode` gives the role 0 for `PUBLIC`. A list that is `NULL` means `acldefault`, and `{}` means nothing at all.
- The schema `public` gives `USAGE` to everyone, and has the owner `pg_database_owner`: `is_public` in `privileges.sql`.
- In a schema, `pg_default_acl` has an addition. Everywhere, it has the whole list that replaces the usual one.
- PostgreSQL deletes a line of `pg_default_acl` that says what is usual.
- `MAINTAIN` exists since PostgreSQL 17, and default privileges of large objects since 18.
- `ALTER TABLE ... OWNER TO` also names views and sequences, and an index, which has no owner of its own: PGDT2003.
- Foreign keys are checked as the owner of the table: an owner without `USAGE` on the schema makes an insertion fail.
- `ALTER ROLE` of a role that the tests share would change every test of the server: `PostgresFixture.Roles` are only used.

## Tests

`SecurityOracleTests` for what PGDT and the servers accept; the cases and mutations `owners*`, `privileges*`, `default-privileges*`, `policy-*` and `row-security`; `SecurityTests` of the convergence tests for the options, the rows that a role sees, and what stays.
