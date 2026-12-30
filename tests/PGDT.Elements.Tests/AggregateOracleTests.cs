namespace PGDT.Elements.Tests;

/// <summary>What PGDT accepts about aggregates, PostgreSQL accepts too, and the other way round.</summary>
[IntegrationTest]
public class AggregateOracleTests(PostgresFixture postgres)
{
    private const string Objects = """
        CREATE SCHEMA app;
        CREATE TYPE app.mood AS ENUM ('sad', 'ok');
        CREATE FUNCTION app.keep(state app.mood, value app.mood) RETURNS app.mood LANGUAGE sql AS 'SELECT $2';
        CREATE FUNCTION app.add(a int, b int) RETURNS int LANGUAGE sql AS 'SELECT a + b';
        CREATE FUNCTION app.add(a text, b text) RETURNS text LANGUAGE sql AS 'SELECT a || b';
        CREATE FUNCTION app.both(a anycompatible, b anycompatible) RETURNS anycompatible LANGUAGE sql AS 'SELECT a';
        CREATE PROCEDURE app.p(a int, b int) LANGUAGE sql AS 'SELECT 1';
        CREATE AGGREGATE app.total(int) (SFUNC = app.add, STYPE = int);
        CREATE TABLE t (n int, v text, m app.mood);

        """;

    private static readonly string[] Valid =
    [
        "CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int)",
        "CREATE OR REPLACE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int)",
        "CREATE AGGREGATE x(int) (SFUNC1 = int4pl, STYPE1 = int, INITCOND1 = 0)",
        "CREATE AGGREGATE x(int) (sfunc = \"int4pl\", stype = \"int4\")",
        "CREATE AGGREGATE x(a int) (STYPE = int4, SFUNC = pg_catalog.int4pl, INITCOND = 0)",
        "CREATE AGGREGATE x(varchar) (SFUNC = app.add, STYPE = text)",
        "CREATE AGGREGATE x(text) (SFUNC = app.add, STYPE = text); CREATE AGGREGATE x(int) (SFUNC = app.add, STYPE = int)",
        "CREATE AGGREGATE x(*) (SFUNC = int8inc, STYPE = bigint, INITCOND = '0')",
        "CREATE AGGREGATE x(app.mood) (SFUNC = app.keep, STYPE = app.mood)",
        "CREATE AGGREGATE x(anycompatible) (SFUNC = app.both, STYPE = anycompatible)",
        "CREATE AGGREGATE x(VARIADIC int[]) (SFUNC = array_cat, STYPE = int[])",
        "CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int, SSPACE = 10, PARALLEL = safe, COMBINEFUNC = app.add)",
        "CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int, FINALFUNC = abs, FINALFUNC_EXTRA = false, FINALFUNC_MODIFY = read_only)",
        "CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int, MSFUNC = int4pl, MINVFUNC = int4mi, MSTYPE = int, MSSPACE = 1, MINITCOND = 0, MFINALFUNC = abs, MFINALFUNC_MODIFY = shareable)",
        "CREATE AGGREGATE x(int) (SFUNC = int4smaller, STYPE = int, SORTOP = <)",
        "CREATE AGGREGATE x(int) (SFUNC = int4smaller, STYPE = int, SORTOP = OPERATOR(pg_catalog.<))",
        "CREATE AGGREGATE x(float8 ORDER BY anyelement) (SFUNC = ordered_set_transition, STYPE = internal, FINALFUNC = percentile_disc_final, FINALFUNC_EXTRA)",
        "CREATE AGGREGATE x(ORDER BY anyelement) (SFUNC = ordered_set_transition, STYPE = internal, FINALFUNC = mode_final, FINALFUNC_EXTRA)",
        "CREATE AGGREGATE x(VARIADIC \"any\" ORDER BY VARIADIC \"any\") (SFUNC = ordered_set_transition_multi, STYPE = internal, FINALFUNC = rank_final, FINALFUNC_EXTRA, HYPOTHETICAL)",
        "CREATE AGGREGATE app.\"X y\"(int) (SFUNC = int4pl, STYPE = int); COMMENT ON AGGREGATE app.\"X y\"(int) IS 'x'",
        "COMMENT ON AGGREGATE app.total(int) IS 'x'",
        "COMMENT ON FUNCTION app.total(int) IS 'x'",
        "ALTER AGGREGATE app.total(int4) OWNER TO app_owner",
        "ALTER FUNCTION app.total(int) OWNER TO app_owner",
        "GRANT EXECUTE ON FUNCTION app.total(int) TO app_reader; REVOKE ALL ON FUNCTION app.total(int) FROM PUBLIC",
        "GRANT EXECUTE ON ROUTINE app.total(int) TO app_reader",
        "CREATE VIEW v AS SELECT app.total(n) AS a FROM t",
        "CREATE VIEW v AS SELECT v, app.total(DISTINCT n ORDER BY n) FILTER (WHERE n > 1) AS a FROM t GROUP BY v HAVING app.total(n) > 1",
        "CREATE VIEW v AS SELECT app.total(n) OVER (PARTITION BY v) + 1 AS a FROM t",
        "CREATE FUNCTION f() RETURNS int LANGUAGE sql AS 'SELECT app.total(n) FROM t'",
        "CREATE FUNCTION f() RETURNS int LANGUAGE sql RETURN (SELECT app.total(n) FROM t)",
        "CREATE MATERIALIZED VIEW v AS SELECT m, app.total(n) AS a FROM t GROUP BY m; CREATE INDEX ON v (a)",
        "CREATE FUNCTION app.total(text) RETURNS int LANGUAGE sql AS 'SELECT 1'",
    ];

    private static readonly (string Script, string Code, string SqlState)[] Invalid =
    [
        ("CREATE AGGREGATE x(int) (SFUNC = nothing, STYPE = int)", "PGDT2011", "42883"),
        ("CREATE AGGREGATE x(int) (SFUNC = app.nothing, STYPE = int)", "PGDT2011", "42883"),
        ("CREATE AGGREGATE x(int, int) (SFUNC = app.add, STYPE = int)", "PGDT2011", "42883"),
        ("CREATE AGGREGATE x(int) (SFUNC = app.p, STYPE = int)", "PGDT2011", "42883"),
        ("CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int, FINALFUNC = app.nothing)", "PGDT2011", "42883"),
        ("CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int, FINALFUNC = app.add)", "PGDT2011", "42883"),
        ("CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int, COMBINEFUNC = nothing)", "PGDT2011", "42883"),
        ("CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int, MSFUNC = nothing, MINVFUNC = int4mi, MSTYPE = int)", "PGDT2011", "42883"),
        ("CREATE AGGREGATE x(nothing) (SFUNC = int4pl, STYPE = int)", "PGDT2010", "42704"),
        ("CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = app.nothing)", "PGDT2010", "42704"),
        ("CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int, MSFUNC = int4pl, MINVFUNC = int4mi, MSTYPE = nothing)", "PGDT2010", "42704"),
        ("CREATE AGGREGATE x(int) (STYPE = int)", "PGDT1062", "42P13"),
        ("CREATE AGGREGATE x(int) (SFUNC = '', STYPE = int)", "PGDT1062", "42883"),
        ("CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = '')", "PGDT1062", "42704"),
        ("CREATE AGGREGATE x(int) (SFUNC = int4pl)", "PGDT1062", "42P13"),
        ("CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int, MSTYPE = int)", "PGDT1062", "42P13"),
        ("CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int, MSFUNC = int4pl)", "PGDT1062", "42P13"),
        ("CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int, MINITCOND = 0)", "PGDT1062", "42P13"),
        ("CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = internal, SERIALFUNC = int4pl)", "PGDT1062", "42P13"),
        ("CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int, PARALLEL = maybe)", "PGDT1062", "42601"),
        ("CREATE AGGREGATE x(int) (SFUNC = int4pl, STYPE = int, FINALFUNC_MODIFY = maybe)", "PGDT1062", "42601"),
        ("CREATE AGGREGATE x(int, int) (SFUNC = int4pl, STYPE = int, SORTOP = <)", "PGDT1062", "42883"),
        ("CREATE AGGREGATE x(*) (SFUNC = int8inc, STYPE = bigint, SORTOP = <)", "PGDT1062", "42P13"),
        ("CREATE AGGREGATE app.total(int) (SFUNC = int4pl, STYPE = int)", "PGDT2002", "42723"),
        ("CREATE FUNCTION app.total(int) RETURNS int LANGUAGE sql AS 'SELECT 1'", "PGDT2002", "42723"),
        ("CREATE AGGREGATE nowhere.x(int) (SFUNC = int4pl, STYPE = int)", "PGDT2005", "3F000"),
        ("COMMENT ON AGGREGATE app.total(text) IS 'x'", "PGDT2003", "42883"),
        ("COMMENT ON AGGREGATE app.add(int, int) IS 'x'", "PGDT2003", "42809"),
        ("COMMENT ON PROCEDURE app.total(int) IS 'x'", "PGDT2003", "42809"),
        ("ALTER AGGREGATE app.nothing(int) OWNER TO app_owner", "PGDT2003", "42883"),
        ("CREATE VIEW v AS SELECT app.total(n, n) AS a FROM t", "PGDT2011", "42883"),
        ("CREATE TABLE x (a int CHECK (app.total(a) > 0))", "PGDT2031", "42803"),
        ("CREATE INDEX ON t (app.total(n))", "PGDT2031", "42803"),
    ];

    [Theory, PostgresVersionData]
    public Task What_PGDT_refuses_PostgreSQL_refuses_too(int version) => Oracle.AgreeAsync(
        postgres, version, Valid.Select(script => Objects + script), Invalid.Select(item => (Objects + item.Script, item.Code, item.SqlState)),
        [(Objects + "CREATE AGGREGATE x (BASETYPE = int, SFUNC = int4pl, STYPE = int)", "PGDT1021")]);
}
