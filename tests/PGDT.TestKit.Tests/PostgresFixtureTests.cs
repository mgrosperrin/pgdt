namespace PGDT.TestKit.Tests;

public class PostgresFixtureTests(PostgresFixture postgres)
{
    private static readonly DatabaseTemplate Numbers = new(
        "numbers", "CREATE TABLE numbers (n int); INSERT INTO numbers SELECT generate_series(1, 3);");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory, UnitTest]
    [InlineData(null, "postgres:18")]
    [InlineData("", "postgres:18")]
    [InlineData("registry.example/pg:{version}-alpine", "registry.example/pg:18-alpine")]
    public void Image_follows_the_pattern(string? pattern, string expected) =>
        PostgresFixture.ImageFor(18, pattern).Should().Be(expected);

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task Server_runs_the_requested_version(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);

        var reported = await database.ScalarAsync<string>("SELECT version()", Token);

        reported.Should().StartWith($"PostgreSQL {version}");
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task Each_test_gets_its_own_copy_of_a_template(int version)
    {
        await using var first = await postgres.CreateDatabaseAsync(version, Numbers, Token);
        await using var second = await postgres.CreateDatabaseAsync(version, Numbers, Token);

        await first.ExecuteAsync("DELETE FROM numbers", Token);

        (await first.ScalarAsync<long>("SELECT count(*) FROM numbers", Token)).Should().Be(0);
        (await second.ScalarAsync<long>("SELECT count(*) FROM numbers", Token)).Should().Be(3);
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task A_disposed_database_is_gone_even_with_an_open_connection(int version)
    {
        await using var observer = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await using var connection = await database.OpenConnectionAsync(Token);

        await database.DisposeAsync();

        (await observer.ScalarAsync<long>(
            $"SELECT count(*) FROM pg_database WHERE datname = '{database.Name}'", Token)).Should().Be(0);
    }
}
