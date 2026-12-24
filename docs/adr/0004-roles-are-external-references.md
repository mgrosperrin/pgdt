---
status: accepted
---

# Roles are external references; ownership, privileges and row-level security are managed

PostgreSQL roles live in the cluster, not in the database. PGDT never creates, alters or drops a role. Definition scripts may name roles (owner, grantee, policy target); each must be a built-in role, `PUBLIC`, or declared in the project as a Role reference, otherwise a Diagnostic is raised. Ownership, `GRANT`/`REVOKE`, default privileges and row-level security policies are part of the Model and of comparisons.

## Consequences

Before applying a script that mentions roles, the generated script checks that those roles exist on the Target and aborts with a clear message if not. Properties left unspecified in the project (owner, privileges) are not compared, so externally managed grants survive a publish unless the user opts in to dropping privileges not in source.
