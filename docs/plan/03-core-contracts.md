# 03: Core model and contracts

Depends on: 02 · Unblocks: 04, 05, 07 and everything after · Size: L

## Goal

Design and build `PGDT.Core`: the Model, names, dependency graph, Diagnostics, options, and the element-kind contract that every later slice plugs into. This is the most consequential design step; it is validated against toy kinds before being frozen.

## Read first

`docs/plan/00-overview.md` (sections 4, 5; rule C13), ADR 0006, ADR 0010, `GLOSSARY.md`, `docs/agents/parsing.md`.

## Requirements

**Names.** Qualified names with PostgreSQL's rules: identifiers fold to lower case unless quoted, quoting and unquoting, the 63-byte limit (PostgreSQL silently truncates longer names, which can collide, so exceeding it is a Diagnostic), Unicode, quoted identifiers containing dots or quotes. A stable `ElementId` is the pair of kind id and qualified name; routines add a signature of input argument types.

**Model.** Immutable, built through a builder. Elements have a kind, an id, properties, optional child elements, an optional origin (file and span) for Diagnostics and navigation, and an optional comment. Decide, with an ADR if you change the default, which things are children (columns, constraints, triggers, policies: identity scoped to a parent) and which are top-level (anything in a schema namespace: tables, views, sequences, indexes, functions, types). Support implicit elements that a statement creates for free (a table's row type, a serial column's sequence, an enum's array type) and external elements that come from References or catalog packs and are never deployed (each records which Reference or pack it comes from, ADR 0011). Provide lookups by id, by kind, by parent, and dependents and dependencies queries.

**Dependency graph.** Typed edges from element to element, each with an optional source span. Deterministic topological ordering with cycle detection that reports the cycle; kinds may declare a cycle breakable (for example mutual foreign keys by adding constraints after creation).

**Diagnostics.** `DiagnosticDescriptor` (code `PGDT####`, category, default severity, help link; its Message ID is its code), `Diagnostic` (descriptor, location, Message arguments), a bag, and formatters that take a culture: MSBuild canonical (`path(line,col): error PGDT2001: message`), plain text, JSON (stable `code`, `severity`, location, `messageId`, `arguments`, and the rendered `message`). A registry that tests use to prove every code has a unique id, a page in `docs/user/diagnostics/` and an entry in the neutral message catalog. Severity control: `TreatWarningsAsErrors`, `WarningsAsErrors`, `NoWarn`.

**Messages and localization** (ADR 0010, rule C13). Build the seam now; translations come in a later phase.

- `Message`: an immutable ID plus ordered, named arguments (strings, numbers, qualified names, spans). Everything a person reads is a Message: Diagnostic text, Difference and operation descriptions, risk notes, progress lines, report sentences, element-kind display names. Diagnostics use their code as ID; other texts use a dotted ID by area (for example `plan.dataLoss.dropColumn`).
- `IMessageCatalog` renders a Message for an explicit `CultureInfo` and falls back to the neutral English entry when a culture has no translation. The neutral catalog is a set of embedded resources with generated typed accessors (default: `.resx`; if you choose another format, say why in `docs/agents/localization.md`). How translations are stored and managed is decided in a later phase and replaces only the catalog implementation: do not choose a translation platform or a message-format library now.
- Entry points turn `--locale` or `PGDT_UI_LANGUAGE` into a culture (decision P11). Nothing below an entry point reads `CultureInfo.CurrentCulture` or `CurrentUICulture`; the culture travels as a parameter to whatever renders.
- A built-in **pseudo-locale** (`qps-ploc`: accented letters, longer text, wrapped in brackets, arguments left intact) belongs to the catalog, so tests and people can see any text that skipped it.
- Authoring rules, written in `docs/agents/localization.md`: whole sentences only; positional or named placeholders; identifiers and SQL fragments only as arguments; no count spelled out by code (phrase for any number, for example "Tables found: {count}") until the later phase picks a formatter that supports plurals; wording a translator can understand without the code.
- Mechanical checks: extend the banned-API list of step 01 so that user-facing sinks (formatters, output writers) accept a Message and not a string, and add a test that fails when a project other than the CLI's output layer writes to the console. The registry test also fails when code uses a Message ID the catalog lacks, or the catalog holds one nothing uses.
- Culture independence: formatting of numbers, dates and SQL uses the invariant culture explicitly (C9).

**Options.** `ProjectOptions` (target PostgreSQL major version, default schema, search path, diagnostic severity controls), and the skeletons of comparison and deployment options that steps 08 and 09 fill.

**Serialization.** Deterministic JSON of a Model (stable ordering, no timestamps), System.Text.Json source-generated, polymorphic by kind, versioned.

**Element-kind contract.** An `IElementKind` with a stable id, the statement kinds it binds, and these capabilities, each an interface so kinds implement only what they need: binding, reference extraction, validation, live catalog reading (per PostgreSQL version range), property comparison (exact, case-insensitive, unordered set, ordered list, normalized expression), planning and scripting (create, alter, replace, drop, rename, each returning operations carrying `DataLoss`, `NonTransactional`, `RequiresExclusiveLock`, a human description (a Message), and a `Phase`: `Early` for dropping foreign keys and anything that must precede structural changes, `Main` for everything else, `Late` for creating foreign keys; the planner of step 09 orders by phase first, then by dependency), item templates, documentation page path. Kinds are discovered by scanning assemblies for implementations, never by a central list. Write the design so each requirement can be expressed by a *table-like toy kind* (children, implicit sequence, cross-kind references, alter versus replace), a *routine-like toy kind* (signature identity, overload, body text), and the real *schema* kind of step 05.

**Test kit additions**: model builders for tests, snapshot helpers for models and diagnostics, and a helper that renders any Message under a chosen culture, the pseudo-locale included.

Out: parsing and binding (05), catalog packs (04), reading databases (07), comparison (08).

## Acceptance criteria

- Toy kinds in the tests exercise every capability above through the public contract, including hierarchical diffs, implicit elements, cross-kind references and a breakable cycle.
- Name tests: case folding, quoting round trips, 63-byte boundary (63 passes, 64 reports), multibyte names measured in bytes, dotted quoted identifiers.
- Topological order is deterministic across runs and insertion orders; cycles are reported with their members.
- Model JSON is byte-identical across runs and round-trips to an equal Model.
- The Diagnostic registry test fails when a code lacks a doc page or a catalog entry.
- Every registered Diagnostic renders under the pseudo-locale with all its arguments intact and no unresolved placeholder.
- A test-only culture with one translated entry is resolved by the catalog with no code change, and a missing entry falls back to English.
- Model JSON and Diagnostic JSON are byte-identical when produced under `en-US`, `fr-FR` and `tr-TR`.
- `docs/agents/extension-points.md` explains, step by step, how to add a kind, a Diagnostic and an option, and is accurate against the toy kinds.

## Documentation

- `docs/agents/extension-points.md` (complete), `docs/agents/architecture.md` (Core section with the contract, in prose and one diagram), `docs/agents/conventions.md` (diagnostic code ranges and naming, Message ID naming), and the new `docs/agents/localization.md` (the seam, authoring rules, the pseudo-locale, how to add a Message; later steps add a section for each surface they own) with a pointer in `AGENTS.md`.
- `docs/user/concepts.md` (Model, Elements, Diagnostics in user words) and `docs/user/diagnostics/index.md` skeleton.
- `GLOSSARY.md`: sharpen **Element**, **Element kind**, **Model**; confirm **User-facing text** and **Message**.
- An ADR only if you change a default decision above.

## Hand-off

Produces: the public contract, the toy kinds (kept as test fixtures), the diagnostic registry, the options skeletons, the Message type, the catalog and its pseudo-locale. Later steps register kinds by implementing the contract; none of them edits a shared list.
