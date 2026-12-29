using PGDT.Core.Diagnostics;
using PGDT.Database;
using PGDT.Deployment;
using PGDT.Elements;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

/// <summary>What the cases and the mutations cannot say about triggers.</summary>
[IntegrationTest]
public class TriggerTests(PostgresFixture postgres)
{
    private const string Function = "CREATE FUNCTION f() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN new.n := new.n + 1; RETURN new; END';";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory, PostgresVersionData]
    public async Task A_trigger_that_changes_stays_disabled(int version)
    {
        static string Script(string condition) => $"{Function} CREATE TABLE t (n int); CREATE TRIGGER x BEFORE INSERT ON t FOR EACH ROW WHEN ({condition}) EXECUTE FUNCTION f(); COMMENT ON TRIGGER x ON t IS 'x'; ALTER TABLE t DISABLE TRIGGER x;";

        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Script("new.n > 0"));

        var script = await PublishAsync(database, version, Script("new.n > 1"));

        // CREATE OR REPLACE enables it.
        script.Should().Contain("CREATE OR REPLACE TRIGGER \"x\"").And.Contain("DISABLE TRIGGER \"x\"").And.NotContain("COMMENT ON");
        await database.ExecuteAsync("INSERT INTO t VALUES (5)", Token);
        (await database.ScalarAsync<int>("SELECT n FROM t", Token)).Should().Be(5);
    }

    [Theory, PostgresVersionData]
    public async Task The_triggers_of_partitions_follow_their_table(int version)
    {
        static string Script(string when, string partition) => $"{Function} CREATE TABLE p (id int, n int) PARTITION BY RANGE (id); CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (10); {partition}"
            + $" CREATE TRIGGER x BEFORE INSERT ON p FOR EACH ROW WHEN ({when}) EXECUTE FUNCTION f();";

        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Script("new.n > 0", ""));
        await PublishAsync(database, version, Script("new.n > 10", "CREATE TABLE p2 PARTITION OF p DEFAULT;"));

        await database.ExecuteAsync("INSERT INTO p VALUES (1, 5), (1, 11), (100, 5), (100, 11)", Token);
        (await database.ScalarAsync<string>("SELECT string_agg(n::text, ' ' ORDER BY id, n) FROM p", Token)).Should().Be("5 12 5 12");
    }

    [Theory, PostgresVersionData]
    public async Task What_only_a_partition_says_is_reported(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync($"""
            {Function}
            CREATE TABLE p (id int, n int) PARTITION BY RANGE (id); CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (10);
            CREATE TRIGGER x BEFORE INSERT ON p FOR EACH ROW EXECUTE FUNCTION f(); CREATE TRIGGER y BEFORE INSERT ON p FOR EACH ROW EXECUTE FUNCTION f();
            ALTER TABLE p1 DISABLE TRIGGER x; COMMENT ON TRIGGER y ON p1 IS 'y';
            """, Token);

        var problems = new DiagnosticBag();
        await using var connection = DatabaseConnection.Create(database.ConnectionString, null, _ => null, problems);
        (await DatabaseReader.ReadAsync(connection!, ElementKinds.All, DatabaseReadOptions.All, problems, Token)).Should().NotBeNull();

        ProductAssemblies.Render(problems.ToImmutable()).Should().ContainAll("DISABLE TRIGGER \"x\"", "COMMENT ON TRIGGER \"y\"").And.NotContain("PGDT0014");
    }

    [Theory, PostgresVersionData]
    public async Task A_trigger_goes_from_a_partition_to_its_table(int version)
    {
        static string Script(string table) => $"{Function} CREATE TABLE p (id int, n int) PARTITION BY RANGE (id); CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (10); CREATE TRIGGER x BEFORE INSERT ON {table} FOR EACH ROW EXECUTE FUNCTION f();";

        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Script("p1"));
        await PublishAsync(database, version, Script("p"));
        await PublishAsync(database, version, Script("p1"));
        await PublishAsync(database, version, Script("p"));

        await database.ExecuteAsync("INSERT INTO p VALUES (1, 5)", Token);
        (await database.ScalarAsync<int>("SELECT n FROM p", Token)).Should().Be(6);
    }

    [Theory, PostgresVersionData]
    public async Task A_trigger_is_a_part_of_its_table(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync($"{Function} CREATE TABLE p (id int, n int) PARTITION BY RANGE (id); CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (10); CREATE TRIGGER x BEFORE INSERT ON p1 FOR EACH ROW EXECUTE FUNCTION f();", Token);
        var model = ConvergenceHarness.Compile(new ConvergenceCase("x", [KeyValuePair.Create("a.sql", SourceText.From(
            $"{Function} CREATE TABLE p (id int, n int) PARTITION BY RANGE (id); CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (10); CREATE TRIGGER x BEFORE INSERT ON p FOR EACH ROW EXECUTE FUNCTION f();"))]), version).Model;

        // The option is about whole objects.
        await ConvergenceHarness.PublishAsync(model, database, options => options.With(DeploymentOptions.DropObjectsNotInSource, false));

        await database.ExecuteAsync("INSERT INTO p VALUES (1, 5)", Token);
        (await database.ScalarAsync<int>("SELECT n FROM p", Token)).Should().Be(6);
    }

    private static Task<string> PublishAsync(PostgresDatabase database, int version, string script) => ConvergenceHarness.PublishAsync(
        ConvergenceHarness.Compile(new ConvergenceCase("x", [KeyValuePair.Create("a.sql", SourceText.From(script))]), version).Model, database);
}
