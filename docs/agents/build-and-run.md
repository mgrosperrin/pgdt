# Build and run

## Toolchain

- .NET 11 SDK; `global.json` accepts any 11.0 feature band. Docker is needed for integration tests only.
- Package versions are in `Directory.Packages.props`, and nowhere else.
- All build output goes to `artifacts/` (`artifacts/bin/<project>/<configuration>`), not to `bin` and `obj` folders in each project.

## Commands

| Goal | Command |
|---|---|
| Build | `dotnet build` |
| Unit tests | `dotnet test --filter Category=Unit` |
| Integration tests on PostgreSQL 17 | `dotnet test --filter Category=Integration` |
| Integration tests on one other version | `PGDT_PG_VERSIONS=19 dotnet test --filter Category=Integration` |
| All supported versions, as CI does | `PGDT_PG_VERSIONS=15,16,17,18,19 PGDT_REQUIRE_DOCKER=1 dotnet test --filter Category=Integration` |
| Build projects with the SDK, as a user does (about 1 min) | `dotnet test tests/PGDT.Sdk.Tests --filter Category=Build` |
| Put the SDK, the templates and the tool in the local feed | `eng/build.sh local-feed` ([how to use it](sdk-and-package.md#try-the-sdk)) |
| Make the programs that need no .NET: the command line and the language server | `eng/build.sh dist linux-x64` (any [platform](../user/guides/installing.md#without-net), from any machine), then `eng/smoke.sh artifacts/dist/pgdt-linux-x64/pgdt artifacts/dist/pgdt-language-server-linux-x64/pgdt-language-server` |
| Write the reference of the command line and the snapshots of its help again | `PGDT_ACCEPT_SNAPSHOTS=1 dotnet test tests/PGDT.Cli.Tests --filter FullyQualifiedName~HelpTests` |
| Compile a project by hand | `dotnet run --project src/PGDT.Cli -- compile --manifest <path>` ([manifest](compiler.md#the-build-manifest)) |
| Benchmarks | `dotnet run -c Release --project tests/PGDT.Benchmarks -- --filter '*'` |
| Fix formatting | `dotnet format` |
| Format, build, unit tests, and SDK tests, and integration tests on all versions | `eng/build.sh all` or `eng/build.ps1 all`; Docker is required |

## Gotchas

- `dotnet test` uses VSTest, through the `xunit.v3.mtp-off` package. The plain `xunit.v3` package switches to Microsoft.Testing.Platform, where `--filter` does not exist and a project with no matching test fails the run.
- `dotnet format` loads the projects in Debug. Without a Debug build of `PGDT.Messages.Generator` it reports `using` lines that are needed: run `eng/build.sh format`, which builds it first.
- After a change in `PGDT.Messages.Generator`, run `dotnet build-server shutdown` if the generated methods look old: the compiler server keeps the previous generator loaded.
- `artifacts/local-feed` is a NuGet source for packages built here, used to test the SDK before publication. `nuget.config` maps every `PGDT.*` package to it, so such a package is never downloaded from nuget.org.
- In a cloud agent session the .NET 11 SDK may be missing. If `builds.dotnet.microsoft.com` is blocked, copy `/usr/share/dotnet` out of the `mcr.microsoft.com/dotnet/sdk:11.0` image. The Docker daemon may also need starting: `dockerd &`.

- Unit tests run with `--blame` in CI: when the test process crashes, `Sequence_*.xml` in the test results names the tests that were running.

## Workflows

| Workflow | Runs |
|---|---|
| `ci.yml` | Build, unit tests, SDK tests and format on Windows and Linux; integration tests on PostgreSQL 15 to 19. The job `CI` sums them up: require that one in branch protection |
| `dist.yml` | Only by hand or from a release: the .NET tool and the programs without .NET, tried on each platform. It publishes nothing |
| `codeql.yml` | Code scanning, skipped while the repository is private |
