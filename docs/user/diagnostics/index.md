# Diagnostics

Every problem that PGDT reports has a code. The first digit tells what it is about.

| Codes | About |
|---|---|
| `PGDT0xxx` | The tool itself and files |
| `PGDT1xxx` | SQL syntax and statements that PGDT does not accept |
| `PGDT2xxx` | Names, references and meaning |
| `PGDT3xxx` | The project, its references and its package |
| `PGDT4xxx` | Deployment and data loss |
| `PGDT5xxx` | Comparison |

## Codes

| Code | Severity | Meaning |
|---|---|---|
| [PGDT2001](PGDT2001.md) | error | A name is too long |
