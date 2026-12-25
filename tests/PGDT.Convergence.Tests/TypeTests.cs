using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Options;
using PGDT.Database;
using PGDT.Deployment;
using PGDT.Elements;
using PGDT.Elements.Types;

namespace PGDT.Convergence.Tests;

/// <summary>What happens to the values when a type changes, which the comparison of two Models cannot show.</summary>
[IntegrationTest]
public class TypeTests(PostgresFixture postgres)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory, PostgresVersionData]
    public async Task Values_follow_the_new_version_of_their_type(int version)
    {
        await using var database = await CreateAsync(version, """
            CREATE TYPE e AS ENUM ('a', 'b', 'c');
            CREATE TYPE c AS (gone int, x int, "Y" e, z text[]);
            CREATE TYPE r AS RANGE (SUBTYPE = int);
            CREATE DOMAIN d AS int DEFAULT 1 CHECK (VALUE > 0);
            CREATE TABLE t (id int, e e, es e[], c c, cs c[], r r, m r_multirange, d d, ds d[]);
            """);
        await database.ExecuteAsync("""
            INSERT INTO t VALUES (1, 'a', '{a,NULL,b}', ROW(NULL, 2, 'b', '{q,NULL}'), NULL, '[1,3)', '{[1,2),[5,)}', 7, '{8,9}'), (2, NULL, '{}', NULL, NULL, 'empty', '{}', NULL, NULL),
                (3, 'b', NULL, ROW(NULL, NULL, NULL, NULL), NULL, '(,)', NULL, 1, '{}')
            """, Token);

        var (codes, _) = await DeployAsync(database, version, """
            CREATE TYPE e AS ENUM ('b', 'a');
            CREATE TYPE c AS (z text[], "Y" e, x int, added int);
            CREATE TYPE r AS RANGE (SUBTYPE = bigint);
            CREATE DOMAIN d AS bigint DEFAULT 1 CHECK (VALUE > 0);
            CREATE TABLE t (id int, e e, es e[], c c, cs c[], r r, m r_multirange, d d, ds d[]);
            """, options => options.With(EnumKind.ReplaceEnums, true).With(DeploymentOptions.BlockOnPossibleDataLoss, false));

        // The conversion of c, where PGDT does not look for the values that go, and the attribute that goes.
        codes.Should().Equal(DeploymentPlan.PossibleDataLoss.Code);
        (await database.ScalarAsync<string>("SELECT string_agg(concat_ws('; ', id, e, es, c, r, m, d, ds), E'\\n' ORDER BY id) FROM t", Token)).Should().Be("""
            1; a; {a,NULL,b}; (2,b,"{q,NULL}",); [1,3); {[1,2),[5,)}; 7; {8,9}
            2; {}; empty; {}
            3; b; (,,,); (,); 1; {}
            """);

        // The new order.
        (await database.ScalarAsync<bool>("SELECT bool_and(e > 'b') FROM t WHERE id = 1", Token)).Should().BeTrue();
    }

    [Theory, PostgresVersionData]
    public async Task An_enumeration_is_only_replaced_when_asked(int version)
    {
        const string After = "CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a e, l e[]);";
        await using var database = await CreateAsync(version, "CREATE TYPE e AS ENUM ('a', 'b'); CREATE TABLE t (a e, l e[]);");

        (await DeployAsync(database, version, After)).Codes.Should().Contain("PGDT4014");
        (await database.ScalarAsync<string>("SELECT enum_range(NULL::e)::text", Token)).Should().Be("{a,b}");

        // Only the values that go matter.
        await database.ExecuteAsync("INSERT INTO t VALUES ('a', '{a}'), ('a', '{a,b}')", Token);
        (await DeployAsync(database, version, After, options => options.With(EnumKind.ReplaceEnums, true))).Codes.Should().Contain(DeploymentPlan.DataLoss.Code);
        (await database.ScalarAsync<string>("SELECT enum_range(NULL::e)::text", Token)).Should().Be("{a,b}");
        await database.ExecuteAsync("UPDATE t SET l = '{a}'", Token);
        await DeployAsync(database, version, After, options => options.With(EnumKind.ReplaceEnums, true));

        (await database.ScalarAsync<string>("SELECT enum_range(NULL::e)::text", Token)).Should().Be("{a}");
        (await database.ScalarAsync<long>("SELECT count(*) FROM t WHERE a = 'a' AND l = '{a}'", Token)).Should().Be(2);
    }

    [Theory, PostgresVersionData]
    public async Task An_attribute_with_values_is_not_dropped(int version)
    {
        const string After = "CREATE TYPE c AS (a int); CREATE TABLE t (c c); CREATE TABLE u (l c[]);";
        await using var database = await CreateAsync(version, "CREATE TYPE c AS (a int, b int); CREATE TABLE t (c c); CREATE TABLE u (l c[]);");
        await database.ExecuteAsync("INSERT INTO t VALUES (ROW(1, 2)), (NULL)", Token);

        (await DeployAsync(database, version, After)).Codes.Should().Contain(DeploymentPlan.DataLoss.Code);
        (await database.ScalarAsync<int>("SELECT (c).b FROM t WHERE c IS NOT NULL", Token)).Should().Be(2);

        await database.ExecuteAsync("TRUNCATE t", Token);
        await DeployAsync(database, version, After);
        (await ConvergenceHarness.CompareAsync(Compile(version, After), database)).Differences.Should().BeEmpty();
    }

    [Theory, PostgresVersionData]
    public async Task The_attributes_of_a_replaced_type_keep_their_values_at_any_depth(int version)
    {
        const string Rest = """
            CREATE TYPE o AS (i c, n int);
            CREATE DOMAIN dc AS c;
            CREATE TABLE t (one c, many c[], nested o, d dc, ds dc[], CHECK ((one).z IS DISTINCT FROM 0));
            """;
        await using var database = await CreateAsync(version, $"CREATE TYPE c AS (a int, z int, gone int); {Rest}");
        await database.ExecuteAsync("INSERT INTO t VALUES (ROW(1, 3, 9), ARRAY[ROW(1, 3, 9)::c], ROW(ROW(1, 3, 9), 4), ROW(1, 3, 9), ARRAY[ROW(1, 3, 9)::dc])", Token);

        // In place, then with a new version of the type: the order in the project is never the one of the database.
        await DeployAsync(database, version, $"CREATE TYPE c AS (a int, b int, z int); {Rest}", options => options.With(DeploymentOptions.BlockOnPossibleDataLoss, false));
        await database.ExecuteAsync("UPDATE t SET one.b = 2, many[1].b = 2, nested.i.b = 2, d = ROW(1, 3, 2), ds = ARRAY[ROW(1, 3, 2)::dc]", Token);
        (await DeployAsync(database, version, $"CREATE TYPE c AS (added text, b int, z int, a bigint); {Rest}")).Codes.Should().BeEmpty();

        foreach (var value in new[] { "one", "many[1]", "(nested).i", "d::c", "ds[1]::c" })
        {
            (await database.ScalarAsync<string>($"SELECT concat_ws(',', ({value}).a, ({value}).b, ({value}).z, ({value}).added) FROM t", Token)).Should().Be("1,2,3", value);
        }

        (await ConvergenceHarness.CompareAsync(Compile(version, $"CREATE TYPE c AS (added text, b int, z int, a bigint); {Rest}"), database)).Differences.Should().BeEmpty();
    }

    [Theory, PostgresVersionData]
    public async Task A_row_without_names_is_refused_when_the_places_are_others(int version)
    {
        const string Before = "CREATE TYPE c AS (lo int, hi int); CREATE TABLE t (id int, v c DEFAULT ROW(1, 100));";
        await using var database = await CreateAsync(version, Before);

        // With and without a new version of the type: the values would be exchanged.
        foreach (var after in new[]
        {
            "CREATE TYPE c AS (hi bigint, lo int); CREATE TABLE t (id int, v c DEFAULT ROW(100, 1));",
            "CREATE TYPE c AS (hi int, lo int); CREATE TABLE t (id int, v c, CHECK (v <> '(0,9)'::c));",
            "CREATE TYPE c AS (hi int, lo int); CREATE DOMAIN d AS c DEFAULT ROW(100, 1)::c; CREATE TABLE t (id int, v c);",
            "CREATE TYPE c AS (lo int, mid int, hi int); CREATE TYPE o AS (i c); CREATE TABLE t (id int, v c, w o[] DEFAULT ARRAY[ROW(ROW(1, 50, 100))::o]);",
            """CREATE TYPE c AS (lo int, mid int, hi int); CREATE TYPE r AS RANGE (SUBTYPE = c); CREATE TABLE t (id int, v c, w r DEFAULT '["(1,50,100)","(2,50,100)"]');""",
            """CREATE TYPE c AS (lo int, mid int, hi int); CREATE TYPE r AS RANGE (SUBTYPE = c); CREATE TABLE t (id int, v c, w r_multirange DEFAULT '{["(1,50,100)","(2,50,100)"]}');""",
            """CREATE TYPE c AS (lo int, mid int, hi int); CREATE TABLE t (id int, v c, w c[] DEFAULT '[2:2]={"(1,50,100)"}');""",
            "CREATE TYPE c AS (lo int, mid int, hi int); CREATE TABLE t (id int, v c DEFAULT CAST('(1,' || '50,100)' AS c));",
        })
        {
            (await DeployAsync(database, version, after)).Codes.Should().Contain("PGDT5002", after);
        }

        const string Others = "CREATE TYPE c AS (hi int, lo int); CREATE TABLE t (id int, v c, CHECK (v <> ROW(0, 9)));";
        (await DeployAsync(database, version, Others)).Codes.Should().Contain("PGDT5002");
        (await DeployAsync(database, version, Others, options => options.With(ComparisonOptions.ExcludeObjectTypes, ["composite-type"]))).Codes.Should().Contain("PGDT5002");
        (await DeployAsync(database, version, Others, options => options.With(ComparisonOptions.ExcludeObjectTypes, ["table"]))).Codes.Should().BeEmpty();

        // Nothing here gives a place to a value.
        (await DeployAsync(database, version, "CREATE TYPE c AS (hi int, lo int); CREATE TYPE e AS ENUM ('ab'); CREATE TABLE t (id int, v c, CHECK ((v).lo > 0 OR 'ab'::e = ('a' || 'b')::e));")).Codes.Should().BeEmpty();
        (await DeployAsync(database, version, "CREATE TYPE c AS (hi int, lo int); CREATE TABLE t (id int, v c, CHECK ((v).lo > 0 OR (v).hi::text ~ '(1|2),(3)'));")).Codes.Should().BeEmpty();
        (await DeployAsync(database, version, "CREATE TYPE c AS (hi int, lo int); CREATE TABLE t (id int, v c, CHECK (((v).lo, (v).hi) <> (0, 9)));")).Codes.Should().BeEmpty();
        (await DeployAsync(database, version, """
            CREATE TYPE c AS (hi int, lo int);
            CREATE TABLE t (id int, v c, n text, CHECK (((v).lo, (v).hi) IN ((1, 2), (3, 4)) OR ((v).lo, (v).hi) IS NOT NULL OR ((v).lo > 0 AND n NOT IN ('(none)', '(a|b){1,2}', '{1,2}', '[1,2)'))));
            """)).Codes.Should().BeEmpty();
        (await DeployAsync(database, version, Before)).Codes.Should().Equal(DeploymentPlan.PossibleDataLoss.Code);

        // In the order of the database, with a new version of the type. New attributes come in the order of the project.
        const string After = "CREATE TYPE c AS (lo bigint, hi int, z int, a int); CREATE TABLE t (id int, v c DEFAULT ROW(1, 100, 7, 8));";
        (await DeployAsync(database, version, After)).Codes.Should().BeEmpty();
        (await database.ScalarAsync<string>("INSERT INTO t (id) VALUES (1) RETURNING concat_ws(',', (v).lo, (v).hi, (v).z, (v).a)", Token)).Should().Be("1,100,7,8");
        const string More = """
            CREATE TYPE n AS ENUM ('9');
            CREATE TYPE c AS (lo bigint, hi int, z int, a int, y n, b int);
            CREATE TABLE t (id int, v c DEFAULT ROW(1, 100, 7, 8, '9', 10));
            """;
        (await DeployAsync(database, version, More)).Codes.Should().BeEmpty();
        (await database.ScalarAsync<string>("INSERT INTO t (id) VALUES (1) RETURNING concat_ws(',', (v).y, (v).b)", Token)).Should().Be("9,10");
    }

    [Theory, PostgresVersionData]
    public async Task What_goes_is_also_looked_for_in_the_rows_that_other_columns_have(int version)
    {
        const string Rest = "CREATE TABLE b (v a, l a[]);";
        await using var database = await CreateAsync(version, $"CREATE TYPE c AS (x int, y int); CREATE TABLE a (k c, m int); {Rest}");
        await database.ExecuteAsync("INSERT INTO b (l) VALUES (ARRAY[ROW(ROW(1, 2), 3)::a])", Token);

        // The table itself is empty.
        (await DeployAsync(database, version, $"CREATE TYPE c AS (x int); CREATE TABLE a (k c, m int); {Rest}")).Codes.Should().Contain(DeploymentPlan.DataLoss.Code);
        (await DeployAsync(database, version, $"CREATE TYPE c AS (x int, y int); CREATE TABLE a (k c); {Rest}")).Codes.Should().Contain(DeploymentPlan.DataLoss.Code);
        (await database.ScalarAsync<string>("SELECT l::text FROM b", Token)).Should().Be("""{"(\"(1,2)\",3)"}""");

        await database.ExecuteAsync("TRUNCATE b", Token);
        (await DeployAsync(database, version, $"CREATE TYPE c AS (x int); CREATE TABLE a (k c); {Rest}")).Codes.Should().Equal(DeploymentPlan.PossibleDataLoss.Code);
    }

    [Theory, PostgresVersionData]
    public async Task A_type_is_never_replaced_by_half(int version)
    {
        const string After = "CREATE DOMAIN d AS int CHECK (VALUE > 0); CREATE TABLE t (l d[]); CREATE TABLE u (l d[]);";
        await using var database = await CreateAsync(version, "CREATE DOMAIN d AS int; CREATE TABLE t (l d[]); CREATE TABLE u (l d[]);");
        await database.ExecuteAsync("INSERT INTO t VALUES ('{1}'); INSERT INTO u VALUES ('{-1}')", Token);

        (await DeployAsync(database, version, After, PerBatch)).Codes.Should().Equal("PGDT4010");
        await database.ExecuteAsync("UPDATE u SET l = '{2}'", Token);
        (await DeployAsync(database, version, After, PerBatch)).Codes.Should().BeEmpty();

        (await ConvergenceHarness.CompareAsync(Compile(version, After), database)).Differences.Should().BeEmpty();

        static OptionSet PerBatch(OptionSet options) => options.With(DeploymentOptions.TransactionMode, TransactionMode.PerBatch);
    }

    [Theory, PostgresVersionData]
    public async Task An_enumeration_becomes_a_text_without_a_question(int version)
    {
        await using var database = await CreateAsync(version, "CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a e);");
        await database.ExecuteAsync("INSERT INTO t VALUES ('a')", Token);

        (await DeployAsync(database, version, "CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a text);")).Codes.Should().BeEmpty();

        (await database.ScalarAsync<string>("SELECT a FROM t", Token)).Should().Be("a");
    }

    [Theory, PostgresVersionData]
    public async Task A_value_that_a_domain_refuses_stops_everything(int version)
    {
        await using var database = await CreateAsync(version, "CREATE DOMAIN d AS int; CREATE DOMAIN n AS int; CREATE TABLE t (a d, b n);");
        await database.ExecuteAsync("INSERT INTO t VALUES (-1, NULL)", Token);

        (await DeployAsync(database, version, "CREATE DOMAIN d AS int CHECK (VALUE > 0); CREATE DOMAIN n AS int; CREATE TABLE t (a d, b n, c int);")).Codes.Should().Equal("PGDT4010");
        (await DeployAsync(database, version, "CREATE DOMAIN d AS int; CREATE DOMAIN n AS int NOT NULL; CREATE TABLE t (a d, b n, c int);")).Codes.Should().Equal("PGDT4010");

        (await database.ScalarAsync<long>("SELECT count(*) FROM pg_attribute WHERE attrelid = 't'::regclass AND attnum > 0", Token)).Should().Be(2);
    }

    [Theory, PostgresVersionData]
    public async Task A_trial_stops_where_it_needs_a_new_value(int version)
    {
        const string After = "CREATE TYPE e AS ENUM ('a', 'b'); CREATE TABLE t (a e DEFAULT 'b');";
        await using var database = await CreateAsync(version, "CREATE TYPE e AS ENUM ('a'); CREATE TABLE t (a e);");

        var (codes, _) = await DeployAsync(database, version, After, isTrial: true);

        codes.Should().Equal("PGDT4015");
        (await database.ScalarAsync<string>("SELECT enum_range(NULL::e)::text", Token)).Should().Be("{a}");

        // Without a use of the value, the trial goes to the end.
        (await DeployAsync(database, version, "CREATE TYPE e AS ENUM ('a', 'b'); CREATE TABLE t (a e, b int);", isTrial: true)).Codes.Should().BeEmpty();
        (await DeployAsync(database, version, After)).Codes.Should().BeEmpty();
        (await database.ScalarAsync<string>("INSERT INTO t DEFAULT VALUES RETURNING a::text", Token)).Should().Be("b");
    }

    private static PGDT.Core.Modeling.Model Compile(int version, string script) =>
        ConvergenceHarness.Compile(new ConvergenceCase("x", [KeyValuePair.Create("a.sql", Text.SourceText.From(script))]), version).Model;

    private async Task<PostgresDatabase> CreateAsync(int version, string script)
    {
        var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await ConvergenceHarness.PublishAsync(Compile(version, script), database);
        return database;
    }

    /// <summary>As <c>pgdt publish</c> does with the usual options.</summary>
    private static async Task<(IEnumerable<string> Codes, DeploymentScript? Script)> DeployAsync(
        PostgresDatabase database, int version, string script, Func<OptionSet, OptionSet>? configure = null, bool isTrial = false)
    {
        var options = configure?.Invoke(OptionSet.Default) ?? OptionSet.Default;
        var problems = new DiagnosticBag();
        await using var target = DatabaseConnection.Create(database.ConnectionString, null, _ => null, problems);
        var snapshot = await DatabaseReader.ReadAsync(target!, ElementKinds.All, DatabaseReadOptions.All, problems, Token);
        await using var connection = await target!.OpenAsync(problems, Token);
        var content = new ScriptContent("1.0.0", new("project", version), new(target.Description, version));
        var deployment = await PreparedDeployment.CreateAsync(
            ElementKinds.All, ModelComparer.Compare(ElementKinds.All, Compile(version, script), snapshot!.Model, options), content, ProductAssemblies.Messages, connection, isPublish: true, Token);
        problems.AddRange(deployment.Diagnostics);
        if (deployment.Script is not null && !problems.ToImmutable().Any(problem => problem.Severity == DiagnosticSeverity.Error))
        {
            await DeploymentExecutor.RunAsync(target, connection!, deployment.Script, options, isTrial, _ => { }, problems, Token);
        }

        return (problems.ToImmutable().Select(problem => problem.Code).Distinct(), deployment.Script);
    }
}
