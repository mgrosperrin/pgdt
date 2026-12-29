---
status: accepted
---

# A project says some privileges, and the rest is not managed entry by entry

[ADR 0004](0004-roles-are-external-references.md) says that roles are references, and that what a project does not say about security is not managed. For an owner, this is one property that has a value or not. For privileges, it cannot be: one database gives `SELECT` to a role of the project, and another privilege to a tool that only this environment has.

- **The privileges of an element are a map**, from `SELECT TO app_reader` to `granted`, `grantable` or `revoked`. "Unmanaged" is about each entry: an entry that the project does not have is not a difference. `dropPrivilegesNotInSource` changes that.
- **`revoked` is a value.** To say nothing and to say no are two things, so `REVOKE` in a project is kept.
- **A map only has what is not as in a new object**, on both sides: neither the privileges of the owner, nor those that PostgreSQL gives to `PUBLIC`. The reader compares with `acldefault`. Without this, each object of a database would have entries, and a change of its owner would change them all.
- **Default privileges are elements, but not objects.** Nobody creates or drops them: they are a setting of a role. So nothing that "drops objects" concerns them, and several statements say parts of one of them.
- **Policies are children of their table**, with conditions that are read as those of a query.

This amends the contract of [ADR 0006](0006-element-kind-contract-and-vertical-slices.md):

| New | Why |
|---|---|
| `PropertyAbsence.Unmanaged` on a map | It is about each entry. `ElementBuilder.Merge` puts the entries of several statements together, and `PlanningContext.KeepUnmanaged` gives to an object that is created again the entries that it had |
| `IElementKind.HasSeveralDefinitions` | `ALTER DEFAULT PRIVILEGES` creates nothing: a second statement completes the first one, and is not a duplicate |
| `IElementKind.CountsAlone` | Default privileges that only the Target has are not a difference, unless the option says so, nor are those of a project that say what is usual |
| `Operation.Protects` | What shows or hides the rows of one table is in one transaction, also with `perBatch` |
| `IElementPlanner.CompletesEveryElement` | Default privileges of the Target can give something to an element that says nothing about privileges |
| `IElementKind.IsObject` | `dropObjectsNotInSource` and the list of what is kept are about objects |
| `IElementKind.AffectsNewElements` | Default privileges count for the objects that are created after them, so they come before |
| `ComparisonContext.IsIgnored` is public | `CountsAlone` has no property to report, so the kind looks at `ignorePrivileges` itself |
| `ProjectOptions.Roles`, `RoleReference` and the reference kind `role` of the build manifest | The roles that a project declares |

No earlier kind needs a change: the new members have a default implementation, and only these properties are maps with `Unmanaged`.

## Considered options

- **One element for each privilege.** Reports would be long, and the dependencies of an object would be those of its privileges.
- **The whole list of an object, managed or not.** One `GRANT` in a project would take back what an administrator gave. This is the option `dropPrivilegesNotInSource`, for those who want it.
- **Leave out what other roles gave.** A `REVOKE` of the project would then do nothing, without a word. The review of step 15 showed it, so a Target says who gave each privilege, and the plan becomes that role for one statement. PGDT itself always gives as the owner, as PostgreSQL does for a superuser.

## Consequences

- To take a privilege, a project says `REVOKE`. The documentation says it first.
- With the default options, PostgreSQL refuses to take a privilege that its role gave to others. With `dropPrivilegesNotInSource`, the statement says `CASCADE`.
- A privilege on a new object is always written, even when it is usual, because the default privileges of the target can give something else.
- A kind that a later step adds has its line in `SecuredKind`.
