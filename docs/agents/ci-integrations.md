# CI integrations

Steps 29 (Azure Pipelines) and 30 (GitHub Actions) complete this page.

- They run `pgdt` and read its [contract](cli.md): the exit code first, then the JSON. They add no logic about databases.
- **Get `pgdt`**: the .NET tool `PGDT.Tool`, or an archive `pgdt-<runtime>.tar.gz` with `SHA256SUMS`, which `.github/workflows/dist.yml` makes.
- **Show the problems of a project**: `dotnet build` writes `obj/<configuration>/<project>.build.json`. `pgdt compile --manifest <that file> --output sarif` gives SARIF for code scanning, with paths from the current folder: run it from the root of the repository. Not tried yet: a real upload. GitHub wants a place for each result, and those without one get the file of the command, or else the root folder.
- **Comment a pull request**: `pgdt report --output markdown --output-file report.md`.
- **Passwords**: in `PGPASSWORD`, never in an argument. With Azure, `--auth entra` uses the workload identity of the job.
- Their languages: they set none, and a user can set `PGDT_UI_LANGUAGE`.
