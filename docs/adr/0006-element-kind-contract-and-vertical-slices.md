---
status: accepted
---

# Add database objects as vertical slices behind one element-kind contract

Every database object family (tables, views, routines…) is an Element kind that plugs into one contract covering binding from scripts, reference extraction, live catalog reading, normalization, comparison, scripting and documentation. Each family is built end to end in its own step, folder and set of tests, rather than building one layer for all families at a time.

## Why

Layer-by-layer work (all parsing, then all diffing, then all scripting) delivers nothing usable until the end and produces steps too large for an agent session. Slices deliver a working build, compare and publish for each family and can run in parallel once the contract and the walking skeleton (steps 03–09) exist.

## Consequences

The contract must be validated against a table-like and a routine-like toy kind before it is frozen (step 03), and step 10 may amend it through a new ADR because the walking skeleton only exercises schemas and extensions. Kinds are discovered by type scanning, not by a central list, so parallel slices do not edit the same file.
