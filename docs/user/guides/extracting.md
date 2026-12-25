# Read a database

`pgdt extract` reads the structure of a database and writes it as a [package](../reference/package-format.md), without scripts:

```
pgdt extract --connection "Host=db.example.com;Database=shop;Username=reader" --output-file shop.pgpac
```

The name of the file, without the extension, is the name of the package. The package has the version of the server. The same structure on the same server gives the same bytes. [Connect to a database](connecting.md) explains the connection string and the password.

The package does not have:

- The schemas of PostgreSQL itself, and temporary objects.
- What belongs to an extension: only the extension is there, with its version and its schema. Extensions are always read, whatever the schemas that you choose.
- The objects that PGDT does not support yet. A warning says how many there are ([PGDT0014](../diagnostics/PGDT0014.md)), except for [a few things](../limitations.md#reading-a-database).

`--include-schemas` and `--exclude-schemas` choose schemas, by their names with commas between them. A schema whose name has a comma cannot be chosen.
