# pgdt

The command line of PostgreSQL Data Tools (PGDT). It compares PostgreSQL databases with projects of definition scripts, and deploys the differences.

```
dotnet tool install --global PGDT.Tool
pgdt report  --source Shop.pgpac --target "Host=localhost;Database=shop;Username=me"
pgdt publish --source Shop.pgpac --target "Host=localhost;Database=shop;Username=me"
```

It works with PostgreSQL 15 to 19, and needs the .NET 11 runtime or a later one. It sends nothing to anyone: no telemetry, and no check for a new version. Documentation: https://github.com/mgrosperrin/pgdt
