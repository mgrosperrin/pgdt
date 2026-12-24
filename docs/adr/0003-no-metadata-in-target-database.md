---
status: accepted
---

# Never write PGDT metadata into the Target database

A Package describes the desired structure only. A publish compares the Target's current structure with it and applies the difference; the Target holds no PGDT history, registry or hash table, and drift is simply the Difference set.

The refactorlog is a project file, shipped inside the Package, that tells the comparison which elements were renamed. It is applied statelessly: a rename entry takes effect only when the Target still has the old name and lacks the new one, and is otherwise ignored, so replaying the same log is harmless.

## Considered options

- **Opt-in registry schema in the Target** (deployment history, per-object definition fingerprints that would remove false differences on views): rejected by the owner. It writes foreign objects into production databases.

## Consequences

Deployment history must come from CI logs, not from the database. Rename detection cannot tell a rename applied last week from one never applied, which is exactly what the stateless rule needs; when the Target contains both names the entry is reported as ambiguous and no rename is attempted.
