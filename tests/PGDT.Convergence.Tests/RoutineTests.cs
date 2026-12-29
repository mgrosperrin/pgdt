using PGDT.Core.Modeling;
using PGDT.Deployment;
using PGDT.Elements;
using PGDT.Refactoring;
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

    [Theory]
    [MemberData(nameof(Renamed))]
    public async Task A_rename_only_changes_the_calls_of_one_function(string script, string from, string to, string? expected, int version)
    {
        var before = new ConvergenceCase("x", [KeyValuePair.Create("a.sql", SourceText.From(script))]);
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, script);
        var result = await ResultAsync();

        var rename = RenameEngine.Rename(ElementKinds.All, ConvergenceHarness.Create(before, version), ElementId.Parse(from), ElementId.Parse(to), cancellationToken: Token);

        if (expected is null)
        {
            rename.HasErrors.Should().BeTrue("a call would mean another function");
            return;
        }

        rename.HasErrors.Should().BeFalse(ProductAssemblies.Render(rename.Diagnostics));
        var after = rename.Apply("a.sql", script);
        after[after.IndexOf("CREATE FUNCTION g", StringComparison.Ordinal)..].Should().Be(expected);
        var model = ConvergenceHarness.Compile(new ConvergenceCase("x", [KeyValuePair.Create("a.sql", SourceText.From(after))]), version).Model;
        var log = Renames.Log(rename.Renames);
        await ConvergenceHarness.PublishAsync(model, database, refactorlog: log);
        (await ResultAsync()).Should().Be(result);
        (await ConvergenceHarness.CompareAsync(model, database)).Differences.Should().BeEmpty();
        (await ConvergenceHarness.PublishAsync(model, database, refactorlog: log)).Should().EndWith("-- Steps: 0\n");

        Task<string?> ResultAsync() => database.ScalarAsync<string>("SELECT g()::text", Token);
    }

    /// <summary>The scripts, the rename, and the last function after it, or nothing when the rename is refused.</summary>
    public static IEnumerable<TheoryDataRow<string, string, string, string?, int>> Renamed()
    {
        const string Two = "CREATE FUNCTION f(a int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 1'; CREATE FUNCTION f(a numeric) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 2'; ";
        const string Counts = "CREATE FUNCTION f(a int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 1'; CREATE FUNCTION f(a int, b int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 2'; ";
        const string Table = "CREATE TABLE t (a int DEFAULT f(1), b numeric DEFAULT f(1.5), CHECK (f(a) = 1), CHECK (f(b) = 2)); CREATE INDEX i ON t (f(b), f(a)); CREATE VIEW v AS SELECT f(a) AS x, f(b) AS y FROM t; ";
        var items = new (string, string, string, string?)[]
        {
            (Two + "CREATE FUNCTION g() RETURNS int LANGUAGE sql AS 'SELECT f(1)'", "function:public.f(numeric)", "function:public.h(numeric)", "CREATE FUNCTION g() RETURNS int LANGUAGE sql AS 'SELECT f(1)'"),
            (Two + "CREATE FUNCTION g() RETURNS int LANGUAGE sql AS 'SELECT f(1)'", "function:public.f(integer)", "function:public.h(integer)", "CREATE FUNCTION g() RETURNS int LANGUAGE sql AS 'SELECT h(1)'"),
            (Two + Table + "CREATE FUNCTION g() RETURNS int LANGUAGE sql AS 'SELECT f(1.0) * 10 + f(1)'", "function:public.f(numeric)", "function:public.h(numeric)", "CREATE FUNCTION g() RETURNS int LANGUAGE sql AS 'SELECT h(1.0) * 10 + f(1)'"),
            (Two + Table + "CREATE FUNCTION g() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT f(1.0) * 10 + f(1); END", "function:public.f(integer)", "function:public.h(integer)", "CREATE FUNCTION g() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT f(1.0) * 10 + h(1); END"),
            (Counts + "CREATE VIEW v AS SELECT f(1) AS x, f(1, 2) AS y; CREATE FUNCTION g() RETURNS int LANGUAGE sql AS 'SELECT f(f(1), f(1, 2))'", "function:public.f(integer, integer)", "function:public.h(integer, integer)",
                "CREATE FUNCTION g() RETURNS int LANGUAGE sql AS 'SELECT h(f(1), h(1, 2))'"),

            ("CREATE FUNCTION f() RETURNS int LANGUAGE sql AS 'SELECT 1'; CREATE FUNCTION g() RETURNS boolean LANGUAGE sql AS 'SELECT ''f''::regproc IS NOT NULL'", "function:public.f()", "function:public.h()", "CREATE FUNCTION g() RETURNS boolean LANGUAGE sql AS 'SELECT ''h''::regproc IS NOT NULL'"),

            // The name exists, for a type that fits better.
            (Two + "CREATE FUNCTION h(a int) RETURNS int LANGUAGE sql AS 'SELECT 3'; CREATE FUNCTION g() RETURNS int LANGUAGE sql AS 'SELECT f(1.5) + h(1)'", "function:public.f(numeric)", "function:public.h(numeric)",
                "CREATE FUNCTION g() RETURNS int LANGUAGE sql AS 'SELECT h(1.5) + h(1)'"),
            ("CREATE FUNCTION f(a numeric) RETURNS int LANGUAGE sql AS 'SELECT 2'; CREATE FUNCTION h(a int) RETURNS int LANGUAGE sql AS 'SELECT 3'; CREATE FUNCTION g() RETURNS int LANGUAGE sql AS 'SELECT f(1)'",
                "function:public.f(numeric)", "function:public.h(numeric)", null),
        };
        return items.SelectMany(item => PostgresVersions.Selected.Select(version => new TheoryDataRow<string, string, string, string?, int>(item.Item1, item.Item2, item.Item3, item.Item4, version)));
    }

    [Theory]
    [MemberData(nameof(Bodies))]
    public async Task What_PostgreSQL_reads_in_a_body_is_there_before(string script, int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);

        await PublishAsync(database, version, script);

        (await PublishAsync(database, version, script)).Should().EndWith("-- Steps: 0\n");
    }

    /// <summary>The first function needs what comes after it.</summary>
    public static IEnumerable<TheoryDataRow<string, int>> Bodies() =>
        from script in (string[])
        [
            "CREATE FUNCTION a() RETURNS bigint LANGUAGE sql AS 'SELECT nextval(''zz'')'; CREATE SEQUENCE zz;",
            "CREATE FUNCTION a() RETURNS bigint LANGUAGE sql AS 'SELECT currval(''zz''::regclass)'; CREATE SEQUENCE zz;",
            "CREATE FUNCTION a() RETURNS regclass LANGUAGE sql AS 'SELECT ''zz''::regclass'; CREATE TABLE zz (a int);",
            "CREATE FUNCTION a() RETURNS oid LANGUAGE sql AS 'SELECT ''zz''::regproc::oid'; CREATE FUNCTION zz() RETURNS int LANGUAGE sql AS 'SELECT 1';",
            "CREATE TABLE a (p regproc DEFAULT 'zz'::regproc, q regprocedure DEFAULT 'zz(integer)'::regprocedure); CREATE FUNCTION zz(x int) RETURNS int LANGUAGE sql AS 'SELECT 1';",
            "CREATE FUNCTION a() RETURNS regtype LANGUAGE sql AS 'SELECT ''zz''::regtype'; CREATE DOMAIN zz AS int;",
            "CREATE FUNCTION a(x hstore) RETURNS text LANGUAGE sql AS 'SELECT x -> ''a'' '; CREATE EXTENSION hstore;",
            "CREATE FUNCTION a(x text) RETURNS boolean LANGUAGE sql AS 'SELECT x % ''abc'' '; CREATE EXTENSION pg_trgm;",
            "CREATE FUNCTION a(x ltree) RETURNS boolean LANGUAGE sql AS 'SELECT x @> x'; CREATE EXTENSION ltree;",
            "CREATE PROCEDURE a() LANGUAGE sql AS 'CALL b(1)'; CREATE PROCEDURE b(x int) LANGUAGE sql AS 'SELECT 1';",
            "CREATE PROCEDURE a(n int) LANGUAGE sql AS 'CALL b(n, y => 2)'; CREATE PROCEDURE b(x int, y int) LANGUAGE sql AS 'SELECT 1';",
            "CREATE PROCEDURE a() LANGUAGE sql AS 'CALL s.b(s.c())'; CREATE SCHEMA s; CREATE PROCEDURE s.b(x int) LANGUAGE sql AS 'SELECT 1'; CREATE FUNCTION s.c() RETURNS int LANGUAGE sql AS 'SELECT 1';",
            "CREATE VIEW v AS SELECT t.f, t.a FROM t; CREATE FUNCTION a() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT x.f FROM t x; END; CREATE FUNCTION b() RETURNS int LANGUAGE sql AS 'SELECT t.f FROM t'; CREATE TABLE t (a int); CREATE FUNCTION f(x t) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT x.a';",
            "CREATE FUNCTION t(t int, x int) RETURNS SETOF int LANGUAGE sql BEGIN ATOMIC SELECT t.a FROM t WHERE t.a = $1 AND t.a = t.x; END; CREATE TABLE t (a int);",
            "CREATE FUNCTION a() RETURNS SETOF int LANGUAGE sql AS 'SELECT x.a FROM t x WHERE x.f > 0 AND EXISTS (SELECT FROM t WHERE (t.f, x.f) = (1, 2))'; CREATE TABLE t (a int); CREATE FUNCTION f(x t) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT x.a';",
            "CREATE PROCEDURE a(n text) LANGUAGE sql BEGIN ATOMIC UPDATE t SET (v, name) = (1, n) WHERE v = 2; UPDATE t SET (name, v) = (SELECT n, 3); END; CREATE TABLE t (id int, v int, name text);",
        ]
        from version in PostgresVersions.Selected
        select new TheoryDataRow<string, int>(script, version);

    [Theory, PostgresVersionData]
    public async Task What_calls_a_name_follows_a_better_function(int version)
    {
        const string Before = """
            CREATE FUNCTION f(a numeric) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 1';
            CREATE TABLE t (a int DEFAULT f(1), g int GENERATED ALWAYS AS (f(a)) STORED, CONSTRAINT c CHECK (f(a) > 0));
            CREATE VIEW v AS SELECT f(a) AS k FROM t;
            CREATE INDEX i ON t (f(a));
            CREATE DOMAIN d AS int DEFAULT f(1) CHECK (f(value) > 0);
            """;
        const string After = Before + " CREATE FUNCTION f(a int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 2';";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Before);
        await database.ExecuteAsync("INSERT INTO t DEFAULT VALUES", Token);

        await PublishAsync(database, version, After);

        (await PublishAsync(database, version, After)).Should().EndWith("-- Steps: 0\n");
        await database.ExecuteAsync("INSERT INTO t DEFAULT VALUES", Token);
        (await database.ScalarAsync<string>("SELECT string_agg(concat_ws(':', a, g, f(a)), ',' ORDER BY a) FROM t", Token)).Should().Be("1:2:2,2:2:2");
        (await database.ScalarAsync<long>("SELECT count(*) FROM pg_depend WHERE refobjid = 'f(numeric)'::regprocedure", Token)).Should().Be(0);

        // The other way round.
        await PublishAsync(database, version, Before);
        (await PublishAsync(database, version, Before)).Should().EndWith("-- Steps: 0\n");

        // A view that stops to call the function that goes, for the other one.
        await PublishAsync(database, version, After + " CREATE VIEW w AS SELECT f(1) AS k;");
        await PublishAsync(database, version, Before + " CREATE VIEW w AS SELECT f(1.5) AS k;");
        (await database.ScalarAsync<int>("SELECT k FROM w", Token)).Should().Be(1);
    }

    private static Task<string> PublishAsync(PostgresDatabase database, int version, string script) => ConvergenceHarness.PublishAsync(
        ConvergenceHarness.Compile(new ConvergenceCase("x", [KeyValuePair.Create("a.sql", SourceText.From(script))]), version).Model, database, options => options.With(DeploymentOptions.BlockOnPossibleDataLoss, false));
}
