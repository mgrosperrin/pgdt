# 23: Language server advanced

Depends on: 22, 18 · Unblocks: none · Size: XL

## Goal

Add the editing features that make PGDT feel like a real database IDE: context-aware completion, signature help, rename with refactorlog recording, and code actions.

## Read first

`docs/agents/language-server.md`, `docs/agents/parsing.md` (token scanner), `docs/agents/comparison.md` and `docs/agents/compiler.md` (the edit engine of step 18).

## Requirements

**Completion.** `libpg_query` cannot parse an incomplete statement, so determine the cursor's context from the token scanner (`Scan`) with a small state machine over the tokens before the cursor, and take symbols from the last good Model of the project. Contexts: statement starts and keywords for the current statement kind; schema names after `schema.`; relation names after `FROM`, `JOIN`, `REFERENCES`, `ON`, `INTO`; column names after `alias.` and in clauses where the relation set is known; types in type positions (built-in from the catalog pack, project types); functions and operators; roles after `OWNER TO`, `TO`, `GRANT ... TO`; extensions; configuration parameters. Ranking: local to the file, then project, then built-ins. Resolve details lazily (signature, kind, owning file). Trigger characters `.` and `"`, and quoting and case rules applied when inserting names.

**Signature help** for routine calls and for `CREATE` clause positions where useful.

**Rename.** `prepareRename` and `rename` for schemas, tables, columns, sequences, views, routines, types, indexes and constraints, built on the edit engine of step 18: edits across files for the definition and every reference, plus the new refactorlog entry created through a workspace edit of the `*.refactorlog.json` file (creating the file when none exists). Occurrences the analysis cannot prove (PL/pgSQL bodies, strings) are surfaced to the user as a candidate list, not edited silently.

**Code actions.** Quick fixes: qualify an ambiguous or unqualified name; add a missing `RoleReference` item; add the extension `CREATE EXTENSION` statement and reference for an unknown extension (with the command to generate a pack when none exists); create a stub definition (new file from a template) for an undefined table, view or function; remove an unused schema qualification; convert `serial` to identity. Each action is a pure workspace edit and is tested.

**Text.** Completion details, signature documentation, code action titles and rename prompts are Messages rendered for the session culture (step 22), never literals.

**Optional, same step if time allows:** semantic tokens that distinguish element kinds, code lens with reference counts. A formatter is out of scope because deparsing drops comments; document that.

Out: IDE-specific UI.

## Acceptance

Scenario tests per context and per action in the in-memory harness; completion for a project of 10,000 elements returns within 150 ms; rename round-trips (rename, recompile, compare the Model to the expected one) on a multi-file project including a column referenced from a view, a constraint and an index; no completion or rename request can corrupt a file (property test over random edits).

## Documentation

`docs/user/ide/` editor feature page (completion, rename and quick fixes explained, with limitations), `docs/agents/language-server.md` (completion contexts, how to add an action), `docs/user/guides/renaming.md` (the editor path).

## Hand-off

Produces: completion, signature help, rename, code actions. Steps 24 and 27 expose them with no extra logic.
