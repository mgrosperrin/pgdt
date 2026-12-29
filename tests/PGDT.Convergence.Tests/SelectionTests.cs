using System.Collections.Immutable;
using PGDT.Core.Modeling;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

/// <summary>Whatever the user chooses or excludes, PostgreSQL accepts the deployment, and nothing else is lost.</summary>
[IntegrationTest]
public class SelectionTests(PostgresFixture postgres)
{
    // A difference that needs another one, in a way that is hard to see.
    private static readonly Dictionary<string, (string Before, string After)> Cases = new()
    {
        ["the default of a key"] = (
            "CREATE TABLE app.a (id int CONSTRAINT a_key PRIMARY KEY); CREATE TABLE app.b (a int CONSTRAINT b_a REFERENCES app.a, keep text);",
            "CREATE TABLE app.a (id int DEFAULT 7 CONSTRAINT a_key PRIMARY KEY); CREATE TABLE app.b (a int);"),
        ["the type of a key"] = (
            "CREATE TABLE app.a (id int CONSTRAINT a_key PRIMARY KEY); CREATE TABLE app.b (a int CONSTRAINT b_a REFERENCES app.a);",
            "CREATE TABLE app.a (id text CONSTRAINT a_key PRIMARY KEY); CREATE TABLE app.b (a int, n int);"),
        ["a key on another column"] = (
            "CREATE TABLE app.a (id int CONSTRAINT a_key UNIQUE, c int); CREATE TABLE app.b (a int CONSTRAINT b_a REFERENCES app.a (id));",
            "CREATE TABLE app.a (id int, c int CONSTRAINT a_key UNIQUE); CREATE TABLE app.b (a int CONSTRAINT b_a REFERENCES app.a (c), n int);"),
        ["a key that goes"] = (
            "CREATE TABLE app.a (id int CONSTRAINT a_key UNIQUE, c int); CREATE TABLE app.b (a int CONSTRAINT b_a REFERENCES app.a (id));",
            "CREATE TABLE app.a (id int, c int); CREATE TABLE app.b (a int, n int);"),
        ["the column of a parent"] = (
            "CREATE TABLE app.p (a int); CREATE TABLE app.c () INHERITS (app.p); CREATE TABLE app.d () INHERITS (app.c);",
            "CREATE TABLE app.p (a int, b int); CREATE TABLE app.c () INHERITS (app.p); CREATE TABLE app.d () INHERITS (app.c); CREATE VIEW app.v AS SELECT b FROM app.d;"),
        ["the lost column of a parent"] = (
            "CREATE TABLE app.p (a int, b int); CREATE TABLE app.c () INHERITS (app.p); CREATE VIEW app.v AS SELECT a, b FROM app.c;",
            "CREATE TABLE app.p (a int); CREATE TABLE app.c () INHERITS (app.p); CREATE VIEW app.v AS SELECT a FROM app.c;"),
        ["an attribute"] = (
            "CREATE TYPE app.c AS (a int); CREATE TABLE app.t (x app.c);",
            "CREATE TYPE app.c AS (a int, b int); CREATE TABLE app.t (x app.c); CREATE VIEW app.v AS SELECT (x).b FROM app.t;"),
        ["an attribute of an attribute"] = (
            "CREATE TYPE app.c AS (a int); CREATE TYPE app.d AS (c app.c); CREATE DOMAIN app.e AS app.d; CREATE TABLE app.t (x app.e); CREATE VIEW app.u AS SELECT x FROM app.t;",
            """
            CREATE TYPE app.c AS (a int, b int); CREATE TYPE app.d AS (c app.c); CREATE DOMAIN app.e AS app.d; CREATE TABLE app.t (x app.e); CREATE VIEW app.u AS SELECT x FROM app.t;
            CREATE VIEW app.v AS SELECT ((x).c).b FROM app.u;
            """),
        ["a table that is not logged"] = (
            "CREATE TABLE app.a (id int CONSTRAINT a_key PRIMARY KEY); CREATE TABLE app.b (a int CONSTRAINT b_a REFERENCES app.a);",
            "CREATE UNLOGGED TABLE app.a (id int CONSTRAINT a_key PRIMARY KEY); CREATE TABLE app.b (a int);"),
        ["a sequence and a default"] = (
            "CREATE SEQUENCE app.s; CREATE TABLE app.t (a int DEFAULT nextval('app.s'), keep int DEFAULT nextval('app.s'));",
            "CREATE SEQUENCE app.s INCREMENT 2; CREATE TABLE app.t (a int);"),
        ["values and a default"] = (
            "CREATE TYPE app.e AS ENUM ('a', 'b'); CREATE TABLE app.t (x app.e DEFAULT 'b', y app.e);",
            "CREATE TYPE app.e AS ENUM ('a', 'c'); CREATE TABLE app.t (x app.e DEFAULT 'a');"),
    };

    [Theory, PostgresVersionData]
    public async Task Each_difference_can_be_chosen_or_excluded(int version)
    {
        foreach (var (name, (before, after)) in Cases)
        {
            var count = 1;
            for (var place = 0; place < count; place++)
            {
                foreach (var isExcluded in new[] { false, true })
                {
                    await using var database = await CreateAsync(before, version);
                    var publish = () => ConvergenceHarness.PublishAsync(Compile(after, version), database, select: comparison =>
                    {
                        count = comparison.Differences.Length;
                        ImmutableArray<string> ids = [comparison.Differences[place].Id];
                        return isExcluded ? new([], ids) : new(ids, []);
                    });
                    await publish.Should().NotThrowAsync("{0}: {1} {2}", name, isExcluded ? "without" : "only", place);
                }
            }

            count.Should().BePositive();
        }
    }

    [Theory, PostgresVersionData]
    public async Task What_nobody_chose_keeps_its_columns(int version)
    {
        foreach (var name in new[] { "the default of a key", "a sequence and a default" })
        {
            await using var database = await CreateAsync(Cases[name].Before, version);

            var script = await ConvergenceHarness.PublishAsync(Compile(Cases[name].After, version), database, select: comparison => new([comparison.Differences[0].Id], []));

            script.Should().NotContain("DROP");
        }
    }

    private static Model Compile(string script, int version) => ConvergenceHarness.Compile(new("selection", [KeyValuePair.Create("a.sql", SourceText.From("CREATE SCHEMA app;\n" + script))]), version).Model;

    private async Task<PostgresDatabase> CreateAsync(string script, int version)
    {
        var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await database.ExecuteAsync("CREATE SCHEMA app;" + script, TestContext.Current.CancellationToken);
        return database;
    }
}
