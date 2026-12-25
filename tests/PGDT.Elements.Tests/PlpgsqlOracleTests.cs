using Npgsql;

namespace PGDT.Elements.Tests;

/// <summary>PostgreSQL runs the functions of <see cref="PlpgsqlTests"/>, and says which ones fail.</summary>
[IntegrationTest]
public class PlpgsqlOracleTests(PostgresFixture postgres)
{
    [Theory]
    [PostgresVersionData]
    public async Task A_call_works_or_fails_as_the_file_says(int version)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await using var connection = await database.OpenConnectionAsync(token);
        await PostgresServer.ExecuteAsync(connection, PlpgsqlTests.Read("schema.sql"), token);
        await PostgresServer.ExecuteAsync(connection, PlpgsqlTests.Read("rows.sql"), token);
        var result = new List<string>();
        foreach (var (call, script) in PlpgsqlTests.Parts("valid.sql"))
        {
            await CheckAsync(call, script, null);
        }

        foreach (var (header, script) in PlpgsqlTests.Parts("broken.sql"))
        {
            var parts = header.Split(' ', 3);
            await CheckAsync(parts[2], script, parts[1]);
        }

        Assert.True(result.Count == 0, string.Join("\n", result));

        async Task CheckAsync(string call, string script, string? state)
        {
            await using var transaction = await connection.BeginTransactionAsync(token);
            PostgresException? found = null;
            await PostgresServer.ExecuteAsync(connection, script.Replace("«", "", StringComparison.Ordinal).Replace("»", "", StringComparison.Ordinal), token);
            try
            {
                await PostgresServer.ExecuteAsync(connection, call, token);
            }
            catch (PostgresException exception)
            {
                found = exception;
            }

            if (found?.SqlState != state)
            {
                result.Add($"{call}: PostgreSQL says {found?.SqlState} {found?.MessageText}, not {state}\n{script}");
            }
        }
    }
}
