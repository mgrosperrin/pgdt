using PGDT.Deployment;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

/// <summary>What the cases and the mutations cannot say about functions and procedures.</summary>
[IntegrationTest]
public class RoutineTests(PostgresFixture postgres)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory, PostgresVersionData]
    public async Task Windows_line_endings_make_the_same_function(int version)
    {
        const string Script = """
            CREATE FUNCTION f() RETURNS int LANGUAGE plpgsql AS $$
            BEGIN
                RETURN 1;
            END;
            $$;
            CREATE PROCEDURE p() LANGUAGE sql AS '
                SELECT f();
            ';
            """;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Script.ReplaceLineEndings("\r\n"));

        (await database.ScalarAsync<bool>("SELECT bool_or(prosrc LIKE '%' || chr(13) || '%') FROM pg_proc WHERE pronamespace = 'public'::regnamespace", Token)).Should().BeFalse();
        (await PublishAsync(database, version, Script.ReplaceLineEndings("\n"))).Should().EndWith("-- Steps: 0\n");

        // Someone created it on Windows.
        await database.ExecuteAsync("CREATE OR REPLACE FUNCTION f() RETURNS int LANGUAGE plpgsql AS E'\\r\\nBEGIN\\r\\n    RETURN 1;\\r\\nEND;\\r\\n'", Token);
        (await PublishAsync(database, version, Script)).Should().EndWith("-- Steps: 0\n");
    }

    [Theory, PostgresVersionData]
    public async Task Another_body_keeps_the_rights_and_what_uses_the_function(int version)
    {
        const string Dependents = " CREATE TABLE t (a int DEFAULT f(1) CHECK (f(a) > 0), b int GENERATED ALWAYS AS (f(a)) STORED); CREATE INDEX i ON t (f(a)); CREATE VIEW v AS SELECT f(a) AS k FROM t;";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, "CREATE FUNCTION f(a int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 1';" + Dependents);
        await database.ExecuteAsync("REVOKE ALL ON FUNCTION f FROM PUBLIC; INSERT INTO t DEFAULT VALUES", Token);
        var before = await StateAsync();

        var script = await PublishAsync(database, version, "CREATE FUNCTION f(a int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 2';" + Dependents);

        script.Should().Contain("CREATE OR REPLACE FUNCTION \"public\".\"f\"(\"a\" integer)").And.Contain("-- Steps: 1\n");
        script = await PublishAsync(database, version, "CREATE FUNCTION f(a int) RETURNS int LANGUAGE sql IMMUTABLE STRICT COST 5 SET work_mem = '1MB' AS 'SELECT 2';" + Dependents);
        script.Should().Contain("ALTER FUNCTION \"public\".\"f\"(integer) STRICT COST 5 SET \"work_mem\" TO '1MB'").And.Contain("-- Steps: 1\n");
        (await StateAsync()).Should().Be(before);

        Task<string?> StateAsync() => database.ScalarAsync<string>(
            "SELECT (SELECT oid || proacl::text FROM pg_proc WHERE proname = 'f') || (SELECT string_agg(oid::text, ',' ORDER BY oid) FROM pg_class WHERE relnamespace = 'public'::regnamespace) || (SELECT string_agg(t::text, ',') FROM t)", Token);
    }

    [Theory, PostgresVersionData]
    public async Task Another_signature_keeps_the_rows(int version)
    {
        static string Script(string argument, string result) => $"CREATE FUNCTION f({argument} int) RETURNS {result} LANGUAGE sql IMMUTABLE AS 'SELECT 3';"
            + " CREATE TABLE t (id int, a int DEFAULT f(1) CHECK (f(a) > 0)); CREATE INDEX i ON t (f(a)); CREATE VIEW v AS SELECT f(a) AS k FROM t; CREATE FUNCTION g() RETURNS bigint LANGUAGE sql AS 'SELECT f(1)';";

        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Script("a", "int"));
        await database.ExecuteAsync("INSERT INTO t VALUES (1), (2)", Token);

        await PublishAsync(database, version, Script("a", "bigint"));
        await PublishAsync(database, version, Script("other", "bigint"));

        (await database.ScalarAsync<long>("SELECT sum(k + g())::bigint FROM v", Token)).Should().Be(12);
    }

    [Theory, PostgresVersionData]
    public async Task Functions_that_call_each_other_work(int version)
    {
        const string Script = """
            CREATE SCHEMA app;
            CREATE FUNCTION app.is_even(n int) RETURNS boolean LANGUAGE sql AS 'SELECT n = 0 OR app.is_odd(n - 1)';
            CREATE FUNCTION app.is_odd(n int) RETURNS boolean LANGUAGE sql AS 'SELECT n <> 0 AND app.is_even(n - 1)';
            """;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);

        var script = await PublishAsync(database, version, Script);

        script.Should().ContainAll("SET check_function_bodies = off;", "RESET check_function_bodies;");
        (await database.ScalarAsync<bool>("SELECT app.is_even(4) AND app.is_odd(3)", Token)).Should().BeTrue();
    }

    [Theory, PostgresVersionData]
    public async Task What_a_function_uses_changes_with_it(int version)
    {
        // PostgreSQL knows what BEGIN ATOMIC uses, and refuses to change it. It knows nothing of a text.
        static string Script(string column) => $"CREATE TABLE t (id int, {column} text); CREATE FUNCTION f() RETURNS text LANGUAGE sql BEGIN ATOMIC SELECT max({column}) FROM t; END;"
            + $" CREATE FUNCTION g() RETURNS text LANGUAGE sql AS 'SELECT max({column}) FROM t';";

        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Script("a"));

        await PublishAsync(database, version, Script("b"));

        await database.ExecuteAsync("INSERT INTO t VALUES (1, 'x')", Token);
        (await database.ScalarAsync<string>("SELECT f() || g()", Token)).Should().Be("xx");
    }

    private static Task<string> PublishAsync(PostgresDatabase database, int version, string script) => ConvergenceHarness.PublishAsync(
        ConvergenceHarness.Compile(new ConvergenceCase("x", [KeyValuePair.Create("a.sql", SourceText.From(script))]), version).Model, database, options => options.With(DeploymentOptions.BlockOnPossibleDataLoss, false));
}
