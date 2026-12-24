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

        // Inside another type, PGDT does not look for the values that go.
        codes.Should().Equal(DeploymentPlan.PossibleDataLoss.Code);
        (await database.ScalarAsync<string>("SELECT string_agg(concat_ws('; ', id, e, es, c, r, m, d, ds), E'\\n' ORDER BY id) FROM t", Token)).Should().Be("""
            1; a; {a,NULL,b}; ("{q,NULL}",b,2,); [1,3); {[1,2),[5,)}; 7; {8,9}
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
