# Connect to a database

Commands that read a database take a connection string, environment variables, or both.

```
pgdt extract --connection "Host=db.example.com;Database=shop;Username=reader" --output shop.pgpac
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
| `Timeout` | `PGCONNECT_TIMEOUT` | `15` | Seconds to wait for the connection |
| `Command Timeout` | | `300` | Seconds that a query can take. `0`: no limit |

The connection string wins over the environment. Service files (`PGSERVICE`) are not supported ([PGDT0015](../diagnostics/PGDT0015.md)). PGDT uses [Npgsql](https://www.npgsql.org/doc/connection-string-parameters.html), and accepts its other keywords.

## The password

Do not put it in the command: other users of the machine can see it, and the shell keeps it in its history. Instead:

- Set `PGPASSWORD`, as CI systems do with their secrets.
- Or send it through the standard input: `pgdt extract --password-stdin ... < password.txt`. PGDT reads the first line.
- Or use a `.pgpass` file.

PGDT never writes a connection string or a password in a message, a package or a report.

## SSL

| `SSL Mode` | The connection is encrypted | The server is checked |
|---|---|---|
| `Disable` | no | no |
| `Prefer` | if the server can | no |
| `Require` | yes | no |
| `VerifyCA` | yes | its certificate |
| `VerifyFull` | yes | its certificate and its name |

Use `VerifyFull` for a server that you reach through a network that you do not control.

## Rights

To read the structure of a database, a role needs the right to connect, and nothing else: PostgreSQL lets every role read its catalogs. It does not need access to your tables, and PGDT never reads your data.

```sql
CREATE ROLE pgdt_reader LOGIN PASSWORD '...';
GRANT CONNECT ON DATABASE shop TO pgdt_reader;
```

PGDT reads in one transaction that cannot write. The result is the database at one moment, even when others change it at the same time. Nobody has to wait for PGDT, except someone who changes an object at the instant when PGDT reads it.
