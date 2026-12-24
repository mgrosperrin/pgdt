using Npgsql;

namespace PGDT.Elements.Tests;

/// <summary>Runs the same scripts in PGDT and in PostgreSQL.</summary>
internal static class Oracle
{
    /// <summary>Fails with everything that they do not agree about.</summary>
    /// <param name="postgres">The servers.</param>
    /// <param name="version">The major version of PostgreSQL.</param>
    /// <param name="valid">What both accept.</param>
    /// <param name="invalid">What both refuse, with the code of PGDT and the one of PostgreSQL.</param>
    /// <param name="strict">What only PGDT refuses, on purpose.</param>
    public static async Task AgreeAsync(
        PostgresFixture postgres, int version, IEnumerable<string> valid, IEnumerable<(string Script, string Code, string SqlState)> invalid, IEnumerable<(string Script, string Code)> strict)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await using var connection = await database.OpenConnectionAsync(token);
        var result = new List<string>();
        foreach (var script in valid)
        {
            await CheckAsync(script, null, null);
        }

        foreach (var (script, code, state) in invalid)
        {
            await CheckAsync(script, code, state);
        }

        foreach (var (script, code) in strict)
        {
            await CheckAsync(script, code, null);
        }

        Assert.True(result.Count == 0, string.Join("\n", result));

        async Task CheckAsync(string script, string? code, string? state)
        {
            var found = await RunAsync(script);
            if (found?.SqlState != state)
            {
                result.Add($"{script}: PostgreSQL says {found?.SqlState} {found?.MessageText}, not {state}");
            }

            // A setting without effect is only a warning, and the advice to name constraints is not even one.
            string[] codes = [.. SchemaAndExtensionTests.Compile(new Core.Options.ProjectOptions { PostgresVersion = version }, script).Diagnostics.Select(diagnostic => diagnostic.Code).Where(item => item is not ("PGDT1012" or "PGDT1033"))];
            if (code is null ? codes.Length > 0 : !codes.Contains(code))
            {
                result.Add($"{script}: PGDT says {string.Join(", ", codes)}, not {code}");
            }
        }

        // Every script starts from an empty database.
        async Task<PostgresException?> RunAsync(string script)
        {
            await using var transaction = await connection.BeginTransactionAsync(token);
            await using var command = new NpgsqlCommand(script, connection, transaction);
            try
            {
                await command.ExecuteNonQueryAsync(token);
                return null;
            }
            catch (PostgresException exception)
            {
                return exception;
            }
        }
    }
}
