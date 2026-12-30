# PostgreSQL Data Tools

Keep the structure of your PostgreSQL database as a project of SQL scripts, and let your pipeline deploy it.

| Task | |
|---|---|
| `PgdtBuild` | Checks the scripts of a project and makes its package |
| `PgdtReport` | Says what a deployment would change, in the summary of the run |
| `PgdtScript` | Writes the SQL script of a deployment |
| `PgdtPublish` | Deploys the package. It destroys no data unless you accept it |
| `PgdtInstall` | Installs the command line `pgdt` |

They connect with a service connection for PostgreSQL, a connection string, or Microsoft Entra ID without any password.

[The guide](https://github.com/mgrosperrin/pgdt/blob/main/docs/user/guides/ci-azure-pipelines.md) shows a whole pipeline.
