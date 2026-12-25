using System.Text.RegularExpressions;
using PGDT.Core.Options;
using PGDT.Elements.Indexes;
using PGDT.Elements.Views;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

/// <summary>What the cases and the mutations cannot say about views.</summary>
[IntegrationTest]
public class ViewTests(PostgresFixture postgres)
{
    private const string Table = "CREATE TABLE t (id int PRIMARY KEY, name text, amount int); ";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory, PostgresVersionData]
    public async Task Another_query_replaces_the_view_and_drops_nothing(int version)
    {
        const string Dependents = " CREATE VIEW over AS SELECT name FROM v; CREATE MATERIALIZED VIEW stored AS SELECT id FROM v; CREATE TABLE rows (r v);";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Table + "CREATE VIEW v AS SELECT id, name FROM t WHERE amount > 1;" + Dependents);
        await database.ExecuteAsync("GRANT SELECT ON v TO PUBLIC", Token);
        var before = await OidsAsync(database);

        var script = await PublishAsync(database, version, Table + "CREATE VIEW v WITH (security_barrier) AS SELECT t.id, upper(name) AS name, amount * 2 AS twice FROM t WHERE amount > 2 OR name IS NULL;" + Dependents);

        StepsOf(script).Should().Equal(["CREATE OR REPLACE VIEW public.v"], "{0}", script);
        (await OidsAsync(database)).Should().Be(before);
        (await database.ScalarAsync<bool>("SELECT has_table_privilege('pg_monitor', 'v', 'SELECT')", Token)).Should().BeTrue("the rights stay");
    }

    [Theory, PostgresVersionData]
    public async Task A_column_changes_its_type_under_views(int version)
    {
        static string Script(string type) => $"""
            CREATE TABLE t (id {type} PRIMARY KEY, name text);
            CREATE VIEW direct AS SELECT id, name FROM t;
            CREATE VIEW other AS SELECT name FROM t;
            CREATE MATERIALIZED VIEW stored AS SELECT id, count(*) AS total FROM direct GROUP BY id;
            CREATE UNIQUE INDEX stored_id ON stored (id);
            CREATE INDEX stored_total ON stored (total DESC) WHERE total > 0;
            CREATE VIEW last AS SELECT max(total) AS most FROM stored;
            COMMENT ON VIEW direct IS 'd';
            COMMENT ON COLUMN stored.total IS 't';
            """;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Script("int"));
        await database.ExecuteAsync("INSERT INTO t VALUES (1, 'a'), (2, 'b')", Token);

        var script = await PublishAsync(database, version, Script("bigint"));

        StepsOf(script).Should().Equal(
            "DROP VIEW public.last", "DROP MATERIALIZED VIEW public.stored", "DROP VIEW public.direct",
            "ALTER TABLE public.t ALTER COLUMN",
            "CREATE VIEW public.direct", "COMMENT ON VIEW public.direct", "ALTER VIEW public.direct",
            "CREATE MATERIALIZED VIEW public.stored", "ALTER MATERIALIZED VIEW public.stored", "COMMENT ON COLUMN public.stored.total",
            "CREATE UNIQUE INDEX stored_id", "CREATE INDEX stored_total", "CREATE VIEW public.last", "ALTER VIEW public.last");
        (await database.ScalarAsync<long>("SELECT count(*) FROM stored", Token)).Should().Be(2, "the rows are computed again");
        await ShouldBeAsync(database, version, Script("bigint"));
    }

    [Theory, PostgresVersionData]
    public async Task A_column_goes_with_a_view_that_shows_all_of_them(int version)
    {
        const string View = " CREATE VIEW v AS SELECT * FROM t; CREATE VIEW w AS SELECT v.* FROM v JOIN t USING (id);";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Table + View);

        var script = await PublishAsync(database, version, "CREATE TABLE t (id int PRIMARY KEY, amount int, late date);" + View);

        script.Should().Contain("DROP VIEW public.w").And.Contain("DROP VIEW public.v");
        await ShouldBeAsync(database, version, "CREATE TABLE t (id int PRIMARY KEY, amount int, late date);" + View);
    }

    [Theory, PostgresVersionData]
    public async Task A_materialized_view_can_be_created_without_its_data(int version)
    {
        const string Script = Table + "CREATE MATERIALIZED VIEW full_one AS SELECT * FROM t; CREATE MATERIALIZED VIEW empty_one AS SELECT * FROM t WITH NO DATA;";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Script);
        (await FilledAsync()).Should().Be("full_one");

        // Neither the option nor what someone did with REFRESH is a difference.
        await database.ExecuteAsync("REFRESH MATERIALIZED VIEW empty_one", Token);
        (await PublishAsync(database, version, Script, options => options.With(MaterializedViewKind.Populate, false))).Should().EndWith("-- Steps: 0\n");
        await PublishAsync(database, version, Script.Replace("*", "id", StringComparison.Ordinal), options => options.With(MaterializedViewKind.Populate, false));
        (await FilledAsync()).Should().BeNull();

        Task<string?> FilledAsync() => database.ScalarAsync<string>("SELECT string_agg(relname, ',' ORDER BY relname) FROM pg_class WHERE relkind = 'm' AND relispopulated", Token);
    }

    [Theory, PostgresVersionData]
    public async Task What_cannot_be_compared_never_computes_a_materialized_view_again(int version)
    {
        const string Script = Table + "CREATE VIEW v AS SELECT now() - interval '1.5 days' AS x FROM t; CREATE MATERIALIZED VIEW m AS SELECT id, now() - interval '1.5 days' AS x FROM t; CREATE INDEX i ON m (id);";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Script);
        var before = await OidsAsync(database);

        var result = await ConvergenceHarness.CompareAsync(Compile(version, Script), database);
        result.Unverifiable.Should().BePositive();
        StepsOf(await PublishAsync(database, version, Script, accepted: "PGDT5001")).Should().Equal("CREATE OR REPLACE VIEW public.v");

        (await OidsAsync(database)).Should().Be(before);
    }

    [Theory, PostgresVersionData]
    public async Task An_index_of_a_materialized_view_is_built_without_stopping_its_readers(int version)
    {
        const string View = Table + "CREATE MATERIALIZED VIEW m AS SELECT id, name FROM t; ";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, View + "CREATE UNIQUE INDEX a ON m (id); CREATE INDEX b ON m (name);");
        const string After = View + "CREATE UNIQUE INDEX a ON m (id); CREATE INDEX b ON m (name DESC); CREATE INDEX c ON m (lower(name));";

        var script = await PublishAsync(database, version, After, options => options.With(IndexKind.CreateConcurrently, true));

        script.Should().Contain("CREATE INDEX CONCURRENTLY c ON public.m").And.Contain("CREATE INDEX CONCURRENTLY b_pgdt ON public.m").And.NotContain("MATERIALIZED");
        await database.ExecuteAsync("REFRESH MATERIALIZED VIEW CONCURRENTLY m", Token);
        await ShouldBeAsync(database, version, After);
    }

    /// <summary>The first words of each step, up to the name.</summary>
    private static IEnumerable<string> StepsOf(string script) => Regex.Matches(script, @"^-- pgdt: step .*\n(?:--.*\n|BEGIN;\n)*(?<sql>(?:CREATE|ALTER|DROP|COMMENT).*)", RegexOptions.Multiline)
        .Select(match => Regex.Match(match.Groups["sql"].Value, @"^(?:ALTER TABLE \S+ ALTER COLUMN|CREATE (?:UNIQUE )?INDEX \w+|[A-Z ]+ [\w.]+)").Value);

    private static Task<string?> OidsAsync(PostgresDatabase database) =>
        database.ScalarAsync<string>("SELECT string_agg(relname || oid || relfilenode, ',' ORDER BY oid) FROM pg_class WHERE relnamespace = 'public'::regnamespace", Token);

    private static Core.Modeling.Model Compile(int version, string script) =>
        ConvergenceHarness.Compile(new ConvergenceCase("x", [KeyValuePair.Create("a.sql", SourceText.From(script))]), version).Model;

    private static async Task<string> PublishAsync(PostgresDatabase database, int version, string script, Func<OptionSet, OptionSet>? configure = null, string? accepted = null) =>
        (await ConvergenceHarness.PublishAsync(Compile(version, script), database, configure, accepted: accepted)).Replace("\"", "", StringComparison.Ordinal);

    private static async Task ShouldBeAsync(PostgresDatabase database, int version, string script)
    {
        var result = await ConvergenceHarness.CompareAsync(Compile(version, script), database);
        result.Differences.Should().BeEmpty();
        result.Diagnostics.Should().BeEmpty();
    }
}
