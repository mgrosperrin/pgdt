# Compatibility

| | Supported |
|---|---|
| PostgreSQL | 15, 16, 17, 18 and 19, in a database that you administrate or in a managed service |
| Command line and builds | Windows, Linux and macOS, on x64 and arm64 |
| .NET | 11, to build projects. The command line and the VS Code extension also exist without .NET |
| VS Code | See [the VS Code extension](ide/vscode.md) |
| Objects | See [what each object supports](limitations.md#objects) |

PostgreSQL 19 is supported with the syntax of PostgreSQL 18: see [SQL syntax](limitations.md#sql-syntax).

## Real databases

PGDT is tried on the databases of known open source applications, as each application creates them. For each one:

1. `pgdt import` makes a project from the database, and the project builds without an error.
2. The project is not different from the database.
3. The project is published to an empty database, which is then not different either.
4. Someone damages this database: tables, columns, constraints, indexes and functions go, and columns appear, lose their default value or change type. One publish repairs it.
5. `pgdt extract` and `pgdt publish` make another copy without a project, which is not different.

*Yes* means that all of this works, and that PGDT leaves nothing without an answer: it reads every object of the application, and finds no false difference and nothing [unverifiable](guides/comparing.md#what-pgdt-cannot-tell).

<!-- eng/corpus.mjs writes this table -->

| Application | License | Tables | Indexes | Views | Functions | PostgreSQL 15 | PostgreSQL 16 | PostgreSQL 17 | PostgreSQL 18 | PostgreSQL 19 |
|---|---|--:|--:|--:|--:|---|---|---|---|---|
| GitLab, forge | MIT | 1,221 | 5,381 | 14 | 260 | yes ¹ | yes ¹ | yes ¹ | yes ¹ | yes ¹ |
| Keycloak, identities | Apache-2.0 | 89 | 205 | 0 | 0 | yes | yes | yes | yes | yes |
| Gitea, forge | MIT | 112 | 482 | 0 | 0 | yes | yes | yes | yes | yes |
| Metabase, analytics | AGPL-3.0 | 118 | 409 | 13 | 0 | yes | yes | yes | yes | yes |
| Kong, API gateway | Apache-2.0 | 35 | 145 | 0 | 2 | yes | yes | yes | yes | yes |
| Apache Airflow, workflows | Apache-2.0 | 50 | 109 | 0 | 0 | yes | yes | yes | yes | yes |
| Miniflux, feed reader | Apache-2.0 | 14 | 42 | 0 | 0 | yes | yes | yes | yes | yes |
| listmonk, newsletters | AGPL-3.0 | 16 | 68 | 3 | 0 | yes | yes | yes | yes | yes |
| Wiki.js, wiki | AGPL-3.0 | 30 | 33 | 0 | 0 | yes | yes | yes | yes | yes |
| Vaultwarden, passwords | AGPL-3.0 | 32 | 40 | 0 | 0 | yes | yes | yes | yes | yes |
| Umami, analytics | MIT | 30 | 127 | 0 | 0 | yes | yes | yes | yes | yes |
| Hasura, GraphQL | Apache-2.0 | 8 | 14 | 0 | 1 | yes | yes | yes | yes | yes |
| Semaphore, automation | MIT | 58 | 124 | 0 | 0 | yes | yes | yes | yes | yes |
| Mattermost, messages | AGPL-3.0 and Apache-2.0 | 79 | 232 | 5 | 0 | yes | yes | yes | yes | yes |
| Grafana, dashboards | AGPL-3.0 | 83 | 237 | 0 | 0 | yes | yes | yes | yes | yes |
| Temporal, workflows | MIT | 39 | 46 | 0 | 0 | yes | yes | yes | yes | yes |
| Zabbix, monitoring | AGPL-3.0 | 207 | 521 | 0 | 64 | yes | yes | yes | yes | yes |
| Directus, content | BUSL-1.1 | 29 | 40 | 0 | 0 | yes | yes | yes | yes | yes |
| n8n, automation | Sustainable Use License | 212 | 548 | 0 | 2 | yes ¹ | yes ¹ | yes ¹ | yes ¹ | yes ¹ |
| Nextcloud, files | AGPL-3.0 | 122 | 353 | 0 | 0 | yes | yes | yes | yes | yes |
| Odoo, ERP | LGPL-3.0 | 543 | 1,341 | 8 | 0 | yes | yes | yes | yes | yes |

<!-- end of the table -->

¹ Some constraints of this application were added with `NOT VALID` and never validated. A project cannot say this: PGDT names them ([PGDT0032](diagnostics/PGDT0032.md)), and a publish validates them.

The dumps are not in this repository, and PGDT is not affiliated with these projects.

## Speed

Measured with PostgreSQL 18 on the same machine, with 4 virtual processors at 2.1 GHz:

| | Tables | Indexes | Functions | Import | Build | Compare | Publish everything | Memory |
|---|---|---|---|---|---|---|---|---|
| Keycloak | 89 | 205 | 0 | 1 s | 1 s | 1 s | 1 s | 169 MB |
| Odoo | 543 | 1,341 | 0 | 5 s | 2 s | 3 s | 8 s | 333 MB |
| GitLab | 1,221 | 5,381 | 260 | 11 s | 5 s | 8 s | 16 s | 513 MB |

The memory is the most that one process used, in any of the steps.

A build that changes one file is faster in an editor, which only reads what changed.
