using PGDT.Core.Diagnostics;
using PGDT.Database;
using PGDT.Elements;

namespace PGDT.Convergence.Tests;

/// <summary>What happens to the data and to what PGDT does not read, which the comparison of two Models cannot show.</summary>
[IntegrationTest]
public class TableTests(PostgresFixture postgres)
{
    [Theory, PostgresVersionData]
    public async Task A_default_value_that_nobody_can_compare_is_set_again(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await PublishAsync(database, version, "CREATE TABLE t (a timestamptz DEFAULT '2020-01-01', b int);");

        var script = await PublishAsync(database, version, "CREATE TABLE t (a timestamptz DEFAULT '2021-01-01', b int);");

        script.Should().Contain("ALTER COLUMN \"a\" SET DEFAULT '2021-01-01'").And.Contain("-- Steps: 1\n");
        (await database.ScalarAsync<bool>("INSERT INTO t (b) VALUES (1) RETURNING a = '2021-01-01'", TestContext.Current.CancellationToken)).Should().BeTrue();
    }

    [Theory, PostgresVersionData]
    public async Task A_sequence_survives_the_column_that_it_belongs_to(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await PublishAsync(database, version, "CREATE TABLE t (a int, id int); CREATE SEQUENCE s OWNED BY t.id;");
        await database.ExecuteAsync("SELECT setval('s', 41)", TestContext.Current.CancellationToken);

        await PublishAsync(database, version, "CREATE TABLE t (a int, id int GENERATED ALWAYS AS (a) STORED); CREATE SEQUENCE s OWNED BY t.id;");

        (await database.ScalarAsync<long>("SELECT nextval('s')", TestContext.Current.CancellationToken)).Should().Be(42);
    }

    [Theory, PostgresVersionData]
    public async Task A_sequence_of_something_that_is_not_read_is_not_read_either(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await database.ExecuteAsync("""
            CREATE TABLE p (id serial, d int) PARTITION BY RANGE (id);
            CREATE TABLE q (a int) PARTITION BY RANGE (a); CREATE SEQUENCE s OWNED BY q.a;
            """, TestContext.Current.CancellationToken);

        var problems = new DiagnosticBag();
        await using var connection = DatabaseConnection.Create(database.ConnectionString, null, _ => null, problems);
        var result = await DatabaseReader.ReadAsync(connection!, ElementKinds.All, DatabaseReadOptions.All, problems, TestContext.Current.CancellationToken);

        result!.Model.Elements.Select(element => element.Id.Kind).Should().NotContain("sequence");
        problems.ToImmutable().Select(problem => problem.Code).Distinct().Should().Equal("PGDT0014");
    }

    private static Task<string> PublishAsync(PostgresDatabase database, int version, string script) =>
        ConvergenceHarness.PublishAsync(ConvergenceHarness.Compile(new ConvergenceCase("x", [KeyValuePair.Create("a.sql", Text.SourceText.From(script))]), version).Model, database);
}
