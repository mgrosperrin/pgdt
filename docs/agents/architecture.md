# Architecture

What exists today. The target layout and the reasons behind it are in `docs/plan/00-overview.md` (sections 4 and 5). Each step adds its projects here when they land.

| Path | Holds |
|---|---|
| `tests/PGDT.TestKit` | PostgreSQL fixture, version selection, snapshots and test categories ([testing.md](testing.md)) |
| `tests/Shared` | Source files compiled into every test project |
| `eng/` | Build scripts and the banned-API list |

There is no product code yet: `src/` starts with step 02.
