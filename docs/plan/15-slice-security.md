# 15: Security: ownership, privileges, row-level security

Depends on: 10, 13, 14 · Unblocks: none · Size: L

## Goal

Build, compare, script and publish **ownership**, **privileges**, **default privileges** and **row-level security policies**, following ADR 0004: roles are external references and never created or altered.

## Read first

`docs/plan/00-slice-checklist.md`, ADR 0004, `docs/agents/deployment.md`, the element-kind pages of every kind that can be owned or granted.

## Scope

- **Role references.** A `RoleReference` item in the `.pgproj` declares an external role (add the item type and design-time support to the SDK of step 06). Built-in roles (`pg_*` from the catalog pack), `PUBLIC` and `CURRENT_USER`/`SESSION_USER` need no declaration; any other role named by a script without a declaration is an error Diagnostic that names the item to add. The plan preflight of step 09 checks declared roles exist on the Target.
- **Ownership.** `ALTER ... OWNER TO` on every owned kind landed so far. **Unspecified means unmanaged**: an element without an owner statement is not compared for owner. When specified, a difference becomes `ALTER ... OWNER TO`.
- **Privileges.** `GRANT` and `REVOKE` on schemas, tables and views, columns, sequences, routines, types and domains (and later families), with `WITH GRANT OPTION` and `GRANTED BY`. Model each element's access list as a set of grants. Normalize PostgreSQL's representation: a null ACL means the defaults for that object kind (owner privileges plus `PUBLIC` defaults such as `EXECUTE` on functions), and the owner's implicit privileges must not appear as differences. Privileges not mentioned in the project are unmanaged: the option `dropPrivilegesNotInSource` (default false) makes them managed.
- **Default privileges.** `ALTER DEFAULT PRIVILEGES [FOR ROLE r] [IN SCHEMA s] GRANT|REVOKE ...` as elements compared as sets.
- **Row-level security.** `ALTER TABLE ... ENABLE|DISABLE|FORCE|NO FORCE ROW LEVEL SECURITY` as table properties, and `CREATE POLICY` (command, permissive or restrictive, roles, `USING`, `WITH CHECK`) with expressions through the canonical expression tree and references validated (columns, functions). Policies are children of their table; replacing a table's column must drive policy recreation through the planner.
- **Planning.** Grants and revokes computed as the minimal set; ownership changes ordered before grants; policy changes `ALTER POLICY` when only roles or expressions change, otherwise drop and create. Privilege changes are idempotent operations.

Out: `SECURITY LABEL` (17), `ALTER SYSTEM`, role membership (`GRANT role TO role`, cluster-level, rejected with a Diagnostic that explains why).

## Acceptance

The slice checklist, plus: tests that default ACLs on every kind do not produce phantom differences on a server where nothing was granted; an owner-less project does not change owners; `dropPrivilegesNotInSource` on and off; a policy referencing a function and a column drives correct recreation order; the undeclared-role Diagnostic and the missing-role-on-target preflight message; convergence on 15–19, including privilege representations that differ by version.

## Documentation

`docs/user/objects/security.md`, `docs/user/reference/project-file.md` (the `RoleReference` item), the checklist docs, `docs/agents/element-kinds/security.md`; update `docs/user/guides/deploying.md` for privilege options and the role preflight.

## Hand-off

Produces: role reference support in the SDK, ownership, privilege, default privilege and policy kinds, and the unspecified-means-unmanaged pattern.
