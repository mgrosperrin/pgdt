---
status: accepted
---

# Compare the Package with the Target's catalog; never use an auxiliary database

Compiling a Database project needs no database at all. It validates syntax and references and produces a Package holding the desired Model. Comparing needs exactly one live connection, to the Target: PGDT reads the Target's `pg_catalog` into a Model of the same shape and compares the two in-process. Script generation and Publish reuse that comparison. No shadow or scratch database is ever created, so nothing beyond the Target itself, no Docker and no second server, is needed anywhere, including CI and the IDEs.

## Considered options

- **Shadow database** (Atlas, migra, pg-schema-diff): deploy the project to a throwaway server and compare catalog to catalog. Exact on views and expressions, but requires a second PostgreSQL instance everywhere. Rejected by the owner.
- **Hybrid** (comparison in-process by default, shadow optional): two comparison paths to maintain. Rejected for v1.

## Consequences

PostgreSQL rewrites views, defaults and expressions, so equality of those parts must be established by normalizing both sides, which is imperfect. The mitigations are part of the design:

- Every element kind ships convergence tests against a real PostgreSQL (see GLOSSARY: Convergence) on versions 15–19; a kind is not done until they pass.
- A normalization miss must degrade to an idempotent operation (`CREATE OR REPLACE`, `SET DEFAULT`), never to a destructive one.
- Parts that cannot be compared reliably are reported as Unverifiable.
- A shadow-database mode stays possible later as an additional comparison source without changing the Model.
