# Connect to a database

Commands that read a database take a connection string, environment variables, or both.

```
pgdt extract --connection "Host=db.example.com;Database=shop;Username=reader" --output-file shop.pgpac
```

## The connection string

It is a list of `keyword=value`, separated by semicolons. A value with a semicolon needs quotes: `Password='a;b'`.

| Keyword | Environment variable | Default | Meaning |
|---|---|---|---|
| `Host` | `PGHOST` | `localhost` | The server, or the folder of a Unix socket |
| `Port` | `PGPORT` | `5432` | |
| `Database` | `PGDATABASE` | the name of the user | |
| `Username` | `PGUSER` | the user of the system | |
| `Password` | `PGPASSWORD` | | See below |
| `Passfile` | `PGPASSFILE` | `~/.pgpass` | A file with passwords, in the format of PostgreSQL |
| `SSL Mode` | `PGSSLMODE` | `Prefer` | See below |
| `Root Certificate` | `PGSSLROOTCERT` | those of the system | The certificate of the authority that signed the one of the server |
| `Channel Binding` | `PGCHANNELBINDING` | `Prefer` | `Require` refuses a server that cannot prove that nobody is in the middle |
| `Timeout` | `PGCONNECT_TIMEOUT` | `15` | Seconds to wait for the connection |
| `Command Timeout` | | `300` | Seconds that a query can take. `0`: no limit |

The connection string wins over a service, and a service over the other variables, as with `psql`. `PGSSLNEGOTIATION`, `PGREQUIREAUTH` and `PGTARGETSESSIONATTRS` work too. PGDT uses [Npgsql](https://www.npgsql.org/doc/connection-string-parameters.html), and accepts its other keywords.

## The password

Do not put it in the command: other users of the machine can see it, and the shell keeps it in its history. Instead:

- Set `PGPASSWORD`, as CI systems do with their secrets.
- Or send it through the standard input: `pgdt extract --password-stdin ... < password.txt`. PGDT reads the first line, in UTF-8.
- Or use a `.pgpass` file.
- Or use no password at all, with [Microsoft Entra ID](#microsoft-entra-id).

A [publish profile](../reference/publish-profile.md) has no place for a password: it only names an environment variable.

PGDT never writes a connection string or a password in a message, a package or a report.

## Service files

When `PGSERVICE` names a service, PGDT reads its settings, as `psql` does. It looks in the file that `PGSERVICEFILE` names, or else in `~/.pg_service.conf` (on Windows, `%APPDATA%\postgresql\.pg_service.conf`), then in `pg_service.conf` in the folder that `PGSYSCONFDIR` names.

```ini
[shop]
host=db.example.com
dbname=shop
user=reader
sslmode=verify-full
```

PGDT knows these settings: `host`, `port`, `dbname`, `user`, `password`, `passfile`, `options`, `connect_timeout`, `application_name`, `sslmode`, `sslnegotiation`, `sslrootcert`, `sslcert`, `sslkey`, `sslpassword`, `channel_binding`, `gssencmode`, `krbsrvname` and `target_session_attrs`. It ignores the ones that change nothing here (`client_encoding`, `fallback_application_name`, `tcp_user_timeout` and `keepalives`), and stops on any other ([PGDT0015](../diagnostics/PGDT0015.md)).

## Microsoft Entra ID

Azure Database for PostgreSQL accepts a token in place of a password. `--auth entra` asks Azure for one:

```
pgdt extract --auth entra --connection "Host=shop.postgres.database.azure.com;Database=shop;Username=reader@example.com" --output-file shop.pgpac
```

`Username` is the name of the role in the database. PGDT uses the first of these identities that works: the variables `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and those of a secret or a certificate, a workload identity, a managed identity, then the account that is signed in to Visual Studio, Visual Studio Code, Azure CLI, Azure PowerShell or Azure Developer CLI. It never opens a browser. Without any: [PGDT0026](../diagnostics/PGDT0026.md).

The connection is encrypted, and the server is checked (`VerifyFull`), unless you write another `SSL Mode`. Those that allow a connection in clear are refused ([PGDT0027](../diagnostics/PGDT0027.md)). With `compare`, both databases get the same token. The other clouds, such as the ones of China and of the government of the United States, are not supported.

## SSL

| `SSL Mode` | The connection is encrypted | The server is checked |
|---|---|---|
| `Disable` | no | no |
| `Prefer` | if the server can | no |
| `Require` | yes | no |
| `VerifyCA` | yes | its certificate |
| `VerifyFull` | yes | its certificate and its name |

With the root certificate `system`, the server is always checked, as with `psql`: PGDT uses `VerifyFull`, and refuses another mode.

Use `VerifyFull` for a server that you reach through a network that you do not control.

## Rights

To read the structure of a database, a role needs the right to connect, and nothing else: PostgreSQL lets every role read its catalogs. It does not need access to your tables, and PGDT never reads your data.

```sql
CREATE ROLE pgdt_reader LOGIN PASSWORD '...';
GRANT CONNECT ON DATABASE shop TO pgdt_reader;
```

PGDT reads in one transaction that cannot write. The result is the database at one moment, even when others change it at the same time. Nobody has to wait for PGDT, except someone who changes an object at the instant when PGDT reads it.
