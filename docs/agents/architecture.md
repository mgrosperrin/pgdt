# Architecture

What exists today. The target layout and the reasons behind it are in `docs/plan/00-overview.md` (sections 4 and 5). Each step adds its projects here when they land.

| Path | Holds |
|---|---|
| `src/PGDT.Text` | Source text, spans, lines, UTF-8 offsets; no dependency |
| `src/PGDT.Parsing` | `ISqlParser` over libpg_query: statements, tokens, splitter, PL/pgSQL, deparse ([parsing.md](parsing.md)) |
| `tests/PGDT.TestKit` | PostgreSQL fixture, version selection, snapshots and test categories ([testing.md](testing.md)) |
| `tests/Shared` | Source files compiled into every test project |
| `tests/PGDT.Benchmarks` | Benchmarks, run by hand |
| `eng/` | Build scripts and the banned-API lists |
