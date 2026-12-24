using Npgsql;

namespace PGDT.Elements.Tests;

/// <summary>What PGDT accepts, PostgreSQL accepts too, and the other way round, except where PGDT is strict on purpose.</summary>
[IntegrationTest]
public class SchemaAndExtensionOracleTests(PostgresFixture postgres)
{
    private static readonly string[] Valid =
    [
        "CREATE SCHEMA a",
        "CREATE SCHEMA IF NOT EXISTS a",
        "CREATE SCHEMA \"With space\"\"and quote\"",
        "CREATE SCHEMA Folded; COMMENT ON SCHEMA folded IS 'c'",
        "CREATE SCHEMA schema; COMMENT ON SCHEMA schema IS E'line\\nbreak'",
        "CREATE SCHEMA é; COMMENT ON SCHEMA \"é\" IS NULL",
        "CREATE SCHEMA a AUTHORIZATION pg_monitor",
        "CREATE SCHEMA a; COMMENT ON SCHEMA a IS ''",
        "CREATE SCHEMA IF NOT EXISTS public; COMMENT ON SCHEMA public IS 'c'",
        "CREATE EXTENSION pg_trgm",
        "CREATE EXTENSION IF NOT EXISTS pg_trgm WITH SCHEMA public",
        "CREATE EXTENSION pg_trgm WITH VERSION '1.6'",
        "CREATE EXTENSION pg_trgm VERSION \"1.6\" SCHEMA public CASCADE",
        "CREATE SCHEMA a; CREATE EXTENSION pg_trgm SCHEMA a; COMMENT ON EXTENSION pg_trgm IS 'c'",
        "CREATE EXTENSION earthdistance CASCADE",
        "CREATE SCHEMA a; CREATE EXTENSION earthdistance SCHEMA a CASCADE; COMMENT ON EXTENSION cube IS 'c'",
        "CREATE SCHEMA a; CREATE EXTENSION cube SCHEMA a; CREATE EXTENSION earthdistance",
        "CREATE SCHEMA a; CREATE EXTENSION cube SCHEMA a; CREATE EXTENSION earthdistance SCHEMA public CASCADE",
        "CREATE EXTENSION IF NOT EXISTS plpgsql WITH SCHEMA pg_catalog; COMMENT ON EXTENSION plpgsql IS 'c'",
        "CREATE EXTENSION IF NOT EXISTS plpgsql",
        "SET statement_timeout = 0; CREATE SCHEMA a",
    ];

    // The name of the pack, then what PostgreSQL says.
    private static readonly (string Script, string Code, string SqlState)[] Invalid =
    [
        ("CREATE SCHEMA a; CREATE SCHEMA a", "PGDT2002", PostgresErrorCodes.DuplicateSchema),
        ("CREATE SCHEMA pg_a", "PGDT2007", PostgresErrorCodes.ReservedName),
        ("CREATE SCHEMA \"pg_\"", "PGDT2007", PostgresErrorCodes.ReservedName),
        ("CREATE SCHEMA information_schema", "PGDT2007", PostgresErrorCodes.DuplicateSchema),
        ("CREATE EXTENSION earthdistance SCHEMA nowhere CASCADE", "PGDT2005", PostgresErrorCodes.InvalidSchemaName),
        ("DROP EXTENSION plpgsql; CREATE EXTENSION plpgsql SCHEMA nowhere CASCADE", "PGDT2005", PostgresErrorCodes.InvalidSchemaName),
        ("CREATE SCHEMA", "PGDT1001", PostgresErrorCodes.SyntaxError),
        ("CREATE SCHEMA a.b", "PGDT1001", PostgresErrorCodes.SyntaxError),
        ("CREATE SCHEMA select", "PGDT1001", PostgresErrorCodes.SyntaxError),
        ("CREATE SCHEMA AUTHORIZATION none", "PGDT1001", PostgresErrorCodes.ReservedName),
        ("CREATE SCHEMA a AUTHORIZATION public", "PGDT1018", PostgresErrorCodes.UndefinedObject),
        ("CREATE SCHEMA IF NOT EXISTS a CREATE TABLE t ()", "PGDT1001", PostgresErrorCodes.FeatureNotSupported),
        ("COMMENT ON SCHEMA a IS 'b'", "PGDT2003", PostgresErrorCodes.InvalidSchemaName),
        ("COMMENT ON EXTENSION pg_trgm IS 'b'", "PGDT2003", PostgresErrorCodes.UndefinedObject),
        ("CREATE EXTENSION pg_trgm; CREATE EXTENSION pg_trgm", "PGDT2002", PostgresErrorCodes.DuplicateObject),
        ("CREATE EXTENSION pg_trgm SCHEMA a", "PGDT2005", PostgresErrorCodes.InvalidSchemaName),
        ("CREATE EXTENSION pg_trgm SCHEMA public SCHEMA public", "PGDT1019", PostgresErrorCodes.SyntaxError),
        ("CREATE EXTENSION pg_trgm CASCADE CASCADE", "PGDT1019", PostgresErrorCodes.SyntaxError),
        ("CREATE EXTENSION nothing_like_this", "PGDT3001", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE EXTENSION pg_trgm VERSION '9.9'", "PGDT3002", PostgresErrorCodes.InvalidParameterValue),
        ("CREATE EXTENSION earthdistance", "PGDT3003", PostgresErrorCodes.UndefinedObject),
        ("DROP EXTENSION plpgsql; CREATE EXTENSION plpgsql SCHEMA public", "PGDT3004", PostgresErrorCodes.FeatureNotSupported),
    ];

    // PostgreSQL accepts these. A definition script says what the database is, not how to change it.
    private static readonly (string Script, string Code)[] Strict =
    [
        ("CREATE SCHEMA a; CREATE SCHEMA IF NOT EXISTS a", "PGDT2002"),
        ("CREATE SCHEMA a CREATE TABLE t ()", "PGDT1017"),
        ("CREATE SCHEMA a AUTHORIZATION CURRENT_USER", "PGDT1018"),
        ("SET search_path = public", "PGDT1011"),
        ("SET \"SEARCH_PATH\" = public", "PGDT1011"),
        ("CREATE SCHEMA a; COMMENT ON SCHEMA a IS 'b'; COMMENT ON SCHEMA a IS NULL", "PGDT2004"),
        ("CREATE TABLE t AS SELECT 1 AS x", "PGDT1007"),
        ("SELECT 1 AS x INTO t", "PGDT1007"),
        ("CREATE TEMP TABLE t ()", "PGDT1008"),
        ("DO $$ BEGIN END $$", "PGDT1006"),
        ("SELECT 1", "PGDT1005"),
        ("CREATE SCHEMA a; ALTER SCHEMA a RENAME TO b", "PGDT1014"),
        ("CREATE SCHEMA a; DROP SCHEMA a", "PGDT1013"),
        ("CREATE EXTENSION pg_trgm; ALTER EXTENSION pg_trgm UPDATE", "PGDT1015"),
        ("COMMENT ON SCHEMA public IS 'b'", "PGDT2003"),
    ];

    [Theory, PostgresVersionData]
    public async Task Pgdt_and_postgresql_agree(int version)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await using var connection = await database.OpenConnectionAsync(token);

        foreach (var script in Valid)
        {
            (await RunAsync(script)).Should().BeNull(script);
            CodesOf(script).Except(["PGDT1012"]).Should().BeEmpty(script);
        }

        foreach (var (script, code, state) in Invalid)
        {
            (await RunAsync(script)).Should().Be(state, script);
            CodesOf(script).Should().Contain(code, script);
        }

        foreach (var (script, code) in Strict)
        {
            (await RunAsync(script)).Should().BeNull(script);
            CodesOf(script).Should().Contain(code, script);
        }

        IEnumerable<string> CodesOf(string script) => SchemaAndExtensionTests.Compile(new Core.Options.ProjectOptions { PostgresVersion = version }, script).Diagnostics
            .Select(diagnostic => diagnostic.Code);

        // Every script starts from an empty database.
        async Task<string?> RunAsync(string script)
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
                return exception.SqlState;
            }
        }
    }
}
