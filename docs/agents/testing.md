# Testing

## Layers

| Layer | Category | What it proves |
|---|---|---|
| Unit | `Unit` | Logic, in process, without Docker |
| Snapshot | `Unit` | Generated scripts and outputs are exactly the accepted ones |
| SDK | `Build` | A project of a user is built, by `dotnet` and by the MSBuild of Visual Studio, with the packages of this repository |
| Oracle | `Integration` | The analyzer reports an error exactly where a real PostgreSQL does: no false error, few misses |
| Convergence | `Integration` | A database made from a project, or published from it, is not different from it, whatever the version ([comparison.md](comparison.md#convergence)) |
| Corpus | `Corpus` | Real-world schemas go through without a crash or a false error |
| LSP and extensions | `Unit` | Protocol exchanges and extension behaviour |
| Visual Studio | manual | A checklist run by the owner |

Unit and snapshot tests, and the integration tests of the kit itself, exist today; each step adds the layers it needs. No CI job runs `Corpus` yet: the step that adds the first corpus test adds the job.

## Add a test project

Name it `tests/PGDT.<Area>.Tests` and add it to `PGDT.slnx`; a test fails when a project of `src`, `tests` or `tools` is missing there. The project file stays almost empty: `Directory.Build.targets` recognises the `.Tests` suffix and adds xUnit, AwesomeAssertions, `PGDT.TestKit` and the shared files of `tests/Shared`.

**Every test needs one category**: `[UnitTest]`, `[BuildTest]`, `[IntegrationTest]` or `[CorpusTest]`, on the class or on the method. CI selects tests by category, so a test without one would silently never run; `Every_test_has_exactly_one_category`, compiled into every test project, fails in that case.

## Use a real PostgreSQL

Take `PostgresFixture` in the test class constructor. It is an assembly fixture: one server per version for the whole assembly, started on first use.

```csharp
public class MyTests(PostgresFixture postgres)
{
    [Theory, PostgresVersionData, IntegrationTest]
    public async Task Something(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version);
        await database.ExecuteAsync("CREATE TABLE t (id int)");
    }
}
```

- `[PostgresVersionData]` gives one case per selected version. `Minimum` and `Maximum` restrict it, for example `[PostgresVersionData(Minimum = 18)]`.
- Each call to `CreateDatabaseAsync` returns a new database, dropped on dispose. Pass a `DatabaseTemplate` to start from shared content: it is built once per server, then cloned.
- Roles belong to the server, not to the database. Tests run in parallel, so give roles unique names and drop them.

| Variable | Effect | Default |
|---|---|---|
| `PGDT_PG_VERSIONS` | Versions to run, for example `15,16,17,18,19` | `17` |
| `PGDT_REQUIRE_DOCKER` | `1` makes a missing Docker a failure instead of a skip; set in CI | not set |
| `PGDT_PG_IMAGE` | Image to use, with `{version}` as placeholder | `postgres:{version}` |

The official images exist for 15 to 19. If a tag is missing for a future version, point `PGDT_PG_IMAGE` at a beta or a mirror.

## Models, kinds and messages

- `ToyProject.Compile(scripts)` gives a Model from SQL, with the simplified kinds of `PGDT.TestKit.ToyKinds`. It runs the real compiler. `Compare` and `Plan` go on from there, without the real planner: `DeploymentPlannerTests` uses that one. Use them to test generic code without real kinds.
- `ProductAssemblies.Render` gives the English wording of a Message, or of Diagnostics, one per line. Pass `PseudoLocale.Culture` to test that an output is localizable.
- `AmbientCulture.ForEach` runs code under `en-US`, `fr-FR` and `tr-TR`, to prove that its result does not depend on the machine.
- `tests/Shared/ProductAssemblyRules.cs` runs in every test project and checks the PGDT assemblies it uses: Diagnostics have a message and a page, messages are used, kinds and options are consistent.

## Snapshots

`Snapshot.Sql`, `Snapshot.Json` and `Snapshot.Text` compare a text **byte for byte** with `Snapshots/<Class>.<Method>[.<variant>].verified.<ext>` next to the test file. Nothing is normalized, so a snapshot also catches a wrong line ending or a stray byte order mark.

On a mismatch the test writes a `.received.` file, ignored by Git, and shows the first line that differs. To accept the new text, run the test with `PGDT_ACCEPT_SNAPSHOTS=1` and review the Git diff. Never set that variable in CI.

A theory shares one snapshot between its cases, which proves that they give the same output. Pass a `variant` when they must differ.
