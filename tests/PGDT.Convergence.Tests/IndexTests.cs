using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Options;
using PGDT.Database;
using PGDT.Deployment;
using PGDT.Elements;
using PGDT.Elements.Indexes;

namespace PGDT.Convergence.Tests;

/// <summary>What the cases and the mutations cannot say about indexes.</summary>
[IntegrationTest]
public class IndexTests(PostgresFixture postgres)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory, PostgresVersionData]
    public async Task A_new_index_is_built_without_a_transaction_when_asked(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, "CREATE TABLE t (a int, b text);");
        await database.ExecuteAsync("INSERT INTO t SELECT i, i FROM generate_series(1, 100) i", Token);

        // The table u is new, so nobody else can use it yet.
        const string Script = "CREATE TABLE t (a int, b text); CREATE UNIQUE INDEX i ON t (a) WHERE b > '0'; COMMENT ON INDEX i IS 'x'; CREATE TABLE u (a int); CREATE INDEX j ON u (a);";
        var script = await PublishAsync(database, version, Script, isConcurrent: true);

        Count(script, "CONCURRENTLY").Should().Be(1);
        script.Should().Contain("CREATE UNIQUE INDEX CONCURRENTLY i ON public.t").And.Contain("CREATE INDEX j ON public.u");
        await ShouldBeAsync(database, version, Script);
    }

    [Theory, PostgresVersionData]
    public async Task A_changed_index_is_replaced_once_the_new_one_is_ready(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, "CREATE TABLE t (a int, b text, c int); CREATE INDEX i ON t (a); CREATE INDEX i_pgdt ON t (b); CREATE INDEX k ON t (c);");
        const string Script = "CREATE TABLE t (a int, b text, c bigint); CREATE INDEX i ON t (a, b); COMMENT ON INDEX i IS 'x'; CREATE INDEX i_pgdt ON t (b); CREATE INDEX k ON t (c DESC);";

        var script = await PublishAsync(database, version, Script, isConcurrent: true);

        // The name i_pgdt is taken. The type of c changes, so its old index cannot stay in the meantime.
        var steps = new[] { "CREATE INDEX CONCURRENTLY i_pgdt1 ON public.t (a, b)", "DROP INDEX public.i;", "ALTER INDEX public.i_pgdt1 RENAME TO i;" };
        steps.Select(step => script.IndexOf(step, StringComparison.Ordinal)).Should().BeInAscendingOrder().And.NotContain(-1);
        script.IndexOf("DROP INDEX public.k;", StringComparison.Ordinal).Should().BePositive().And.BeLessThan(script.IndexOf("CREATE INDEX CONCURRENTLY k ON", StringComparison.Ordinal));
        await ShouldBeAsync(database, version, Script);
    }

    [Theory, PostgresVersionData]
    public async Task A_build_that_fails_leaves_everything_else_in_place(int version)
    {
        const string Before = "CREATE TABLE p (a int, b int, d int); CREATE UNIQUE INDEX pi ON p (a); CREATE INDEX pb ON p (b, d); CREATE TABLE c (a int REFERENCES p (a));";
        const string After = "CREATE TABLE p (a int, b int, e int); CREATE UNIQUE INDEX pi ON p (a) INCLUDE (b); CREATE INDEX pb ON p (b); CREATE UNIQUE INDEX bad ON p (b); CREATE TABLE c (a int REFERENCES p (a));";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Before);
        await database.ExecuteAsync("INSERT INTO p VALUES (1, 1), (2, 1); INSERT INTO c VALUES (1);", Token);

        // An index that a foreign key uses is in the transaction, and the others are built once it is committed.
        var (snapshot, _) = await ReadAsync(database);
        var operations = Plan(version, After, snapshot.Model, isConcurrent: true).Operations;
        operations.Select(operation => operation.NonTransactional).Should().BeInAscendingOrder();
        operations.Where(operation => operation.NonTransactional).Select(operation => operation.Element.Name.Name).Should().BeEquivalentTo("pb", "bad");

        var publish = () => PublishAsync(database, version, After, isConcurrent: true);
        await publish.Should().ThrowAsync<Exception>();

        var orphan = () => database.ExecuteAsync("INSERT INTO c VALUES (999)", Token);
        (await orphan.Should().ThrowAsync<Npgsql.PostgresException>()).Which.SqlState.Should().Be(Npgsql.PostgresErrorCodes.ForeignKeyViolation);
        await database.ExecuteAsync("UPDATE p SET b = a", Token);
        (snapshot, _) = await ReadAsync(database);
        await RunAsync(database, Plan(version, After, snapshot.Model, isConcurrent: true));
        await ShouldBeAsync(database, version, After);
    }

    [Theory, PostgresVersionData]
    public async Task An_index_that_is_not_valid_is_made_again(int version)
    {
        const string Script = "CREATE TABLE t (a int); CREATE UNIQUE INDEX i ON t (a);";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("CREATE TABLE t (a int); INSERT INTO t VALUES (1), (1);", Token);
        var build = () => database.ExecuteAsync("CREATE UNIQUE INDEX CONCURRENTLY i ON t (a)", Token);
        await build.Should().ThrowAsync<Npgsql.PostgresException>();
        await database.ExecuteAsync("TRUNCATE t", Token);

        var (snapshot, problems) = await ReadAsync(database);

        problems.Select(problem => problem.Code).Should().Equal("PGDT0019");
        foreach (var isConcurrent in new[] { false, true })
        {
            var plan = Plan(version, Script, snapshot.Model, isConcurrent);
            plan.Operations.Select(operation => WithoutQuotes(operation.Sql)).Should().Equal(
                "DROP INDEX public.i", isConcurrent ? "CREATE UNIQUE INDEX CONCURRENTLY i ON public.t (a)" : "CREATE UNIQUE INDEX i ON public.t (a)");
            await RunAsync(database, plan);
            await ShouldBeAsync(database, version, Script);

            // As if it had failed again.
            await database.ExecuteAsync("UPDATE pg_index SET indisvalid = false WHERE indexrelid = 'i'::regclass", Token);
        }
    }

    [Theory, PostgresVersionData]
    public async Task An_index_moves_to_another_tablespace(int version)
    {
        // A tablespace belongs to the server, that other tests use.
        var space = $"space_{Guid.NewGuid():N}";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await using (var connection = await database.OpenConnectionAsync(Token))
        {
            foreach (var statement in new[] { "SET allow_in_place_tablespaces = on", $"CREATE TABLESPACE {space} LOCATION ''" })
            {
                await using var command = new Npgsql.NpgsqlCommand(statement, connection);
                await command.ExecuteNonQueryAsync(Token);
            }
        }

        try
        {
            await PublishAsync(database, version, "CREATE TABLE t (a int, b int CONSTRAINT k UNIQUE); CREATE INDEX i ON t (a);");
            var script = $"CREATE TABLE t (a int, b int CONSTRAINT k UNIQUE USING INDEX TABLESPACE {space}); CREATE INDEX i ON t (a) TABLESPACE {space}; CREATE INDEX n ON t (a) TABLESPACE {space};";

            var result = await PublishAsync(database, version, script);

            result.Should().Contain($"ALTER INDEX public.i SET TABLESPACE {space};").And.Contain($"ALTER INDEX public.k SET TABLESPACE {space};").And.NotContain("DROP");
            await ShouldBeAsync(database, version, script);
            (await database.ScalarAsync<long>($"SELECT count(*) FROM pg_indexes WHERE tablespace = '{space}'", Token)).Should().Be(3);

            // A script that says nothing accepts any tablespace.
            await ShouldBeAsync(database, version, "CREATE TABLE t (a int, b int CONSTRAINT k UNIQUE); CREATE INDEX i ON t (a); CREATE INDEX n ON t (a);");
        }
        finally
        {
            await database.ExecuteAsync("DROP TABLE IF EXISTS t", CancellationToken.None);
            await database.ExecuteAsync($"DROP TABLESPACE {space}", CancellationToken.None);
        }
    }

    [Theory, PostgresVersionData]
    public async Task A_comment_on_the_index_of_a_constraint_is_reported(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("CREATE TABLE t (a int PRIMARY KEY); COMMENT ON INDEX t_pkey IS 'x'", Token);

        (await ReadAsync(database)).Problems.Select(problem => ProductAssemblies.Render([problem])).Should().ContainSingle().Which.Should().Contain("PGDT0018").And.Contain("COMMENT ON INDEX");
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    private static PGDT.Core.Modeling.Model Compile(int version, string script) =>
        ConvergenceHarness.Compile(new ConvergenceCase("x", [KeyValuePair.Create("a.sql", Text.SourceText.From(script))]), version).Model;

    /// <summary>The names of the result have no quotes, which makes it easier to read.</summary>
    private static async Task<string> PublishAsync(PostgresDatabase database, int version, string script, bool isConcurrent = false) =>
        WithoutQuotes(await ConvergenceHarness.PublishAsync(Compile(version, script), database, options => options.With(IndexKind.CreateConcurrently, isConcurrent)));

    private static string WithoutQuotes(string sql) => sql.Replace("\"", "", StringComparison.Ordinal);

    private static async Task ShouldBeAsync(PostgresDatabase database, int version, string script)
    {
        var result = await ConvergenceHarness.CompareAsync(Compile(version, script), database);
        result.Differences.Should().BeEmpty();
        result.Diagnostics.Should().BeEmpty();
    }

    private static DeploymentPlan Plan(int version, string script, PGDT.Core.Modeling.Model target, bool isConcurrent) => DeploymentPlanner.Plan(
        ElementKinds.All, ModelComparer.Compare(ElementKinds.All, Compile(version, script), target, OptionSet.Default.With(IndexKind.CreateConcurrently, isConcurrent)), version);

    private static async Task RunAsync(PostgresDatabase database, DeploymentPlan plan)
    {
        foreach (var operation in plan.Operations)
        {
            await database.ExecuteAsync(operation.Sql, Token);
        }
    }

    private static async Task<(DatabaseSnapshot Snapshot, IReadOnlyList<Diagnostic> Problems)> ReadAsync(PostgresDatabase database)
    {
        var problems = new DiagnosticBag();
        await using var connection = DatabaseConnection.Create(database.ConnectionString, null, _ => null, problems);
        var snapshot = await DatabaseReader.ReadAsync(connection!, ElementKinds.All, DatabaseReadOptions.All, problems, Token);
        return (snapshot!, problems.ToImmutable());
    }
}
