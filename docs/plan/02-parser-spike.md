# 02: Parser spike and parsing layer

Depends on: 01 · Unblocks: 03 and all later steps · Size: M

## Goal

Decide how PGDT parses PostgreSQL SQL, with evidence, then build the two lowest layers on that decision: `PGDT.Text` (source text and spans) and `PGDT.Parsing` (statements, tokens, PL/pgSQL, deparse). Finalize ADR 0008.

## Read first

`docs/plan/00-overview.md`, ADR 0005 and 0008, `docs/agents/testing.md`.

## Questions the spike must answer, each with evidence in the ADR

1. Which wrapper? Evaluate the `pgsqlparser` NuGet package first, then `Npgquery`, then an own P/Invoke binding to libpg_query. For each: licence (of the wrapper and of libpg_query), supported runtime identifiers (win-x64, win-arm64, linux-x64, linux-arm64, linux-musl-x64, osx-x64, osx-arm64), trimming and Native AOT, maintenance activity.
2. Does it give node locations (byte offsets) on statements and on sub-nodes, a token scanner that works on invalid SQL, PL/pgSQL parsing (`pg_query_parse_plpgsql`), deparse, and the protobuf bytes (so node types can come from `pg_query.proto` and the native binding stays swappable)?
3. Is it safe to call concurrently (8 threads, 1,000 statements each), and how fast is it (10,000 statements)?
4. How does it behave on syntax from PostgreSQL 15 to 19? Build a corpus of DDL covering every family in overview section 3 per version. Record what the PostgreSQL 18 grammar rejects, especially syntax new in 19 (verify that failure is a normal error result, never a crash).
5. Can a syntax error be mapped to line and column?

If the first candidate fails a must-have (locations, scanner, PL/pgSQL, licence), move to the next and record why.

## Scope

In:

- `PGDT.Text`: `SourceText` (UTF-8 and UTF-16 input, BOM, CRLF and LF), `TextSpan`, `LinePositionSpan`, and conversion between UTF-8 byte offsets (what libpg_query reports), character offsets and line and column. Test with multibyte text and CRLF.
- `PGDT.Parsing`: `ISqlParser` with `ParseScript(SourceText)` returning statements (span, node kind, node) and syntax errors (message, position); `Scan(SourceText)` returning tokens with spans; `ParsePlpgsql(...)`; `Deparse(node)`; a statement splitter used later by the deployment executor, which must respect dollar quoting, quoted identifiers and comments. Node types come from a pinned copy of `pg_query.proto` if the binding exposes bytes; otherwise from the wrapper, isolated behind small helpers.
- A parsing benchmark (BenchmarkDotNet) and a note on native binaries per RID and who needs which (SDK package, CLI, language server, extensions).
- Update ADR 0008 to `accepted` with an evidence table, or supersede it.

Out: any semantic analysis, Diagnostics (step 03 defines them; here a parse error is plain data), element binding.

## Acceptance criteria

- The ADR has a capability-by-candidate table backed by tests or benchmark output that a reviewer can re-run.
- At least 200 statements in the corpus parse, grouped by family and version, as tests.
- Byte-offset mapping tests with multibyte characters and CRLF pass; a syntax error reports the right line and column.
- Concurrency test passes; parallel parse results equal sequential ones.
- PostgreSQL 19-only syntax returns an error result, not an exception.
- `deparse(parse(x))` reparses to a tree equal to the original after locations are ignored, for the whole corpus.

## Documentation

- `docs/adr/0008-libpg-query-parser.md` (status and evidence).
- `docs/agents/parsing.md`: how to parse, how offsets work, the swappable-binding rule, gotchas found. Add a pointer in `AGENTS.md`. Update `docs/agents/architecture.md`.
- `THIRD-PARTY-NOTICES.md` with every native and managed dependency added.
- `docs/user/limitations.md`: SQL syntax is parsed with the PostgreSQL 18 grammar; what that means for 15 and 19.

## Hand-off

Produces: `SourceText`, `TextSpan`, `LinePositionSpan`, `ISqlParser`, the statement splitter, the token scanner, the PL/pgSQL entry point, the RID matrix. Step 03 builds `SourceSpan`-style locations on `PGDT.Text`.
