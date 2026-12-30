# Testing

## Layers

| Layer | Category | What it proves |
|---|---|---|
| Unit | `Unit` | Logic, in process, without Docker |
| Snapshot | `Unit` | Generated scripts and outputs are exactly the accepted ones |
| SDK | `Build` | A project of a user is built, by `dotnet` and by the MSBuild of Visual Studio, with the packages of this repository |
| Oracle | `Integration` | The analyzer reports an error exactly where a real PostgreSQL does: no false error, few misses |
| Convergence | `Integration` | A database made from a project, or published from it, is not different from it, whatever the version ([comparison.md](comparison.md#convergence)) |
| Corpus | `eng/corpus.mjs` | The databases of 21 real applications go through every command without a false error or a false difference ([below](#real-databases)) |
| Fuzz | in the others | Damaged scripts, files and packages give a Diagnostic, never a crash ([below](#fuzz)) |
| LSP and extensions | `Unit` | Protocol exchanges and extension behaviour |
| Visual Studio | `extensions/visualstudio/test.ps1`, in CI too, and by hand | A person works with projects in the experimental instance ([tests](visual-studio-extension.md#tests), [checklist](visual-studio-manual-test.md)) |

## Add a test project

Name it `tests/PGDT.<Area>.Tests` and add it to `PGDT.slnx`; a test fails when a project of `src`, `tests` or `tools` is missing there. The project file stays almost empty: `Directory.Build.targets` recognises the `.Tests` suffix and adds xUnit, AwesomeAssertions, `PGDT.TestKit` and the shared files of `tests/Shared`.

**Every test needs one category**: `[UnitTest]`, `[BuildTest]` or `[IntegrationTest]`, on the class or on the method. CI selects tests by category, so a test without one would silently never run; `Every_test_has_exactly_one_category`, compiled into every test project, fails in that case.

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

## Real databases

`eng/corpus.mjs` tries PGDT on the databases of the applications of `tests/corpus/corpus.json`. It needs Docker.

```
node eng/corpus.mjs schemas            # starts each application on PostgreSQL 15 and dumps its database: 20 minutes
eng/build.sh local-feed                # PGDT as it is here
node eng/corpus.mjs check --postgres 18 gitea kong
node eng/corpus.mjs cultures kong      # the same files in the United States, in France and in Turkey
node eng/corpus.mjs table              # writes the table of docs/user/compatibility.md
```

- `check` imports, builds, compares, publishes to an empty database, damages it, repairs it, and makes a copy with `extract`. Each comparison must be empty. Only constraints that the application added with `NOT VALID` can differ from a project.
- A step that takes more than a minute, or more than 1.5 GB of memory in one process, is a failure. GitLab has 22,000 elements: it is the benchmark of the whole tool.
- `artifacts/corpus/<application>-<version>/` has the project and the answer of each command, and `<application>-<version>.json` the times.
- The workflow **Corpus** does all this every month, and fails when the page in the repository does not say the same.

**To add an application**, give its image with a digest, its environment and its license in `corpus.json`. `{host}`, `{user}`, `{password}` and `{database}` are replaced. The dumps stay out of the repository: their licenses are not ours.

When one fails, add the smallest script that shows it as a [convergence case](comparison.md#convergence), then correct it.

## Fuzz

`Fuzz.Run` runs an attempt many times with random numbers: `FuzzTests` damages the scripts and the files of the convergence cases, and `PackageTests` damages packages. What comes out must be a Diagnostic. An exception is a bug, and so is a query that takes the whole stack.

A usual run always tries the same cases, so that a build does not fail by chance. `PGDT_FUZZ=100` tries a hundred times more, which differ each time, and `PGDT_FUZZ_SEED=<seed>` tries again the one that a failure names.

An attempt that takes two minutes never ends: the whole process stops and says its seed. `dotnet test` then fails, but shows "Passed!" for the tests before it, and not the seed. Run the program itself, as `corpus.yml` does:

```sh
PGDT_FUZZ=100 dotnet run --project tests/PGDT.Convergence.Tests -c Release -- -class PGDT.Convergence.Tests.FuzzTests
```

## Interrupted deployments

`DeploymentExecutorTests` cuts the connection, or stops the publish, at each step of a deployment: the database is then as before, and the message says so. `SharedDatabaseTests` deploys a shell and its plugins in every order.

## Secrets and languages

`SecretTests` runs the commands that connect to a database, and looks for the password in all that is said and written, scripts included, whether they succeed or not. It does the same with the value of a variable, which only a script has. The tests of the actions and of the Azure Pipelines tasks do it for their inputs. `LocalizationTests`, for the command line and for the language server, look for text that is the same in the pseudo-locale, and `SentenceTests` for sentences in the sources. The tests of the actions and of the tasks put marks around their messages (`marksWords`), and look for words outside. When you add a command or a request, add it there.
