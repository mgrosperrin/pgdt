namespace PGDT.Elements.Tests;

/// <summary>What PGDT accepts about extended statistics, PostgreSQL accepts too, and the other way round.</summary>
[IntegrationTest]
public class StatisticsOracleTests(PostgresFixture postgres)
{
    private const string Objects = """
        CREATE SCHEMA app;
        CREATE TABLE t (a int, b text, p point, x xml, c1 int, c2 int, c3 int, c4 int, c5 int, c6 int, c7 int);
        CREATE VIEW v AS SELECT a, b FROM t;
        CREATE MATERIALIZED VIEW m AS SELECT a, b FROM t;
        CREATE STATISTICS known ON a, b FROM t;

        """;

    private static readonly string[] Valid =
    [
        "CREATE STATISTICS s ON a, b FROM t",
        "CREATE STATISTICS app.s (mcv, mcv) ON a, (b || 'x') FROM public.t",
        "CREATE STATISTICS s ON (a), (b) FROM t",
        "CREATE STATISTICS s ON lower(b) FROM t",
        "CREATE STATISTICS s ON (random() + a) FROM t",
        "CREATE STATISTICS s ON a, b FROM m",
        "ALTER STATISTICS known SET STATISTICS 10; COMMENT ON STATISTICS known IS 'x'; ALTER STATISTICS known OWNER TO app_owner",
    ];

    private static readonly (string Script, string Code, string SqlState)[] Invalid =
    [
        ("CREATE STATISTICS s (nothing) ON a, b FROM t", "PGDT1062", "42601"),
        ("CREATE STATISTICS s (mcv) ON lower(b) FROM t", "PGDT1062", "0A000"),
        ("CREATE STATISTICS s ON a FROM t", "PGDT1062", "42P17"),
        ("CREATE STATISTICS s ON (a) FROM t", "PGDT1062", "42P17"),
        ("CREATE STATISTICS s ON a, a FROM t", "PGDT1062", "42701"),
        ("CREATE STATISTICS s ON a, b, c1, c2, c3, c4, c5, c6, c7 FROM t", "PGDT1062", "54011"),
        ("CREATE STATISTICS s ON a, b FROM v", "PGDT1062", "42809"),
        ("CREATE STATISTICS s ON a, b FROM nothing", "PGDT2014", "42P01"),
        ("CREATE STATISTICS s ON a, nothing FROM t", "PGDT2012", "42703"),
        ("CREATE STATISTICS s ON a, (nothing + 1) FROM t", "PGDT2012", "42703"),
        ("CREATE STATISTICS s ON a, nothing(b) FROM t", "PGDT2011", "42883"),
        ("CREATE STATISTICS s ON a, x FROM t", "PGDT2028", "0A000"),
        ("CREATE STATISTICS s ON a, count(b) FROM t", "PGDT2031", "42803"),
        ("CREATE STATISTICS s ON a, ((SELECT 1)) FROM t", "PGDT2024", "0A000"),
        ("CREATE STATISTICS known ON a, b FROM t", "PGDT2002", "42710"),
        ("CREATE STATISTICS nowhere.s ON a, b FROM t", "PGDT2005", "3F000"),
        ("ALTER STATISTICS nothing SET STATISTICS 1", "PGDT2003", "42704"),
        ("COMMENT ON STATISTICS nothing IS 'x'", "PGDT2003", "42704"),
    ];

    [Theory, PostgresVersionData]
    public Task What_PGDT_refuses_PostgreSQL_refuses_too(int version) =>
        Oracle.AgreeAsync(postgres, version, Valid.Select(script => Objects + script), Invalid.Select(item => (Objects + item.Script, item.Code, item.SqlState)), []);
}
