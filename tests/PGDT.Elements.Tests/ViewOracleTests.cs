using Npgsql;

namespace PGDT.Elements.Tests;

/// <summary>What PGDT accepts about views, PostgreSQL accepts too, and the other way round.</summary>
[IntegrationTest]
public class ViewOracleTests(PostgresFixture postgres)
{
    private const string Tables = """
        CREATE TABLE t (a int PRIMARY KEY, b text, c timestamptz, j jsonb, n int[], v varchar(9), m numeric(10, 2));
        CREATE TABLE u (a int, d date, w text);
        CREATE TYPE pair AS (x int, y text);
        CREATE TABLE p (id int, pair pair);

        """;

    private static readonly string[] Valid =
    [
        "CREATE VIEW x AS SELECT 1",
        "CREATE VIEW x AS SELECT * FROM t",
        "CREATE VIEW x AS TABLE t",
        "CREATE VIEW x AS VALUES (1, 'a'), (2, 'b')",
        "CREATE VIEW x (k, l) AS VALUES (1, 'a')",
        "CREATE VIEW x (k) AS SELECT a, b FROM t",
        "CREATE VIEW x AS SELECT t FROM t",
        "CREATE VIEW x AS SELECT t.a, u.d FROM t, u WHERE t.a = u.a",
        "CREATE VIEW x AS SELECT * FROM t JOIN u USING (a)",
        "CREATE VIEW x AS SELECT * FROM t NATURAL JOIN u",
        "CREATE VIEW x AS SELECT a, t.a AS other FROM t FULL JOIN u USING (a)",
        "CREATE VIEW x AS SELECT o.a FROM t AS o LEFT JOIN (u AS i JOIN p ON i.a = p.id) ON o.a = i.a",
        "CREATE VIEW x AS SELECT q.k FROM t AS q (k)",
        "CREATE VIEW x AS SELECT k.a FROM (SELECT a FROM t) k",
        "CREATE VIEW x AS SELECT l.d FROM t, LATERAL (SELECT u.d FROM u WHERE u.a = t.a LIMIT 1) l",
        "CREATE VIEW x AS SELECT a, e, i FROM t, unnest(n) WITH ORDINALITY AS z (e, i)",
        "CREATE VIEW x AS SELECT g FROM generate_series(1, 10) g",
        "CREATE VIEW x AS SELECT z.k, z.l FROM jsonb_to_recordset('[]') AS z (k int, l text)",
        "CREATE VIEW x AS SELECT count(*), sum(a), max(b) FROM t",
        "CREATE VIEW x AS SELECT a, b, count(*) FROM t GROUP BY a",
        "CREATE VIEW x AS SELECT lower(b) AS l, count(*) FROM t GROUP BY 1 HAVING count(*) > 1 ORDER BY 2 DESC, l",
        "CREATE VIEW x AS SELECT b, v, count(*) FROM t GROUP BY GROUPING SETS ((b), (v), ())",
        "CREATE VIEW x AS SELECT a, row_number() OVER w, lag(b) OVER (w ROWS 1 PRECEDING) FROM t WINDOW w AS (ORDER BY c)",
        "CREATE VIEW x AS SELECT a FROM t UNION ALL SELECT a FROM u ORDER BY a LIMIT 3",
        "CREATE VIEW x AS (SELECT a FROM t EXCEPT SELECT a FROM u) INTERSECT SELECT 1",
        "CREATE VIEW x AS WITH q AS (SELECT a FROM t) SELECT * FROM q",
        "CREATE VIEW x AS WITH RECURSIVE q (k) AS (SELECT 1 UNION ALL SELECT k + 1 FROM q WHERE k < 5) SELECT k FROM q",
        "CREATE RECURSIVE VIEW x (k) AS SELECT 1 UNION ALL SELECT k + 1 FROM x WHERE k < 5",
        "CREATE VIEW x AS SELECT DISTINCT ON (b) b, c FROM t ORDER BY b, c DESC NULLS LAST",
        "CREATE VIEW x AS SELECT a FROM t WHERE EXISTS (SELECT FROM u WHERE u.a = t.a) AND a IN (SELECT a FROM u)",
        "CREATE VIEW x AS SELECT a FROM t WHERE a = ANY (n) OR a > ALL (SELECT a FROM u)",
        "CREATE VIEW x AS SELECT (pair).x, (pair).y, (p.pair).x AS again FROM p",
        "CREATE VIEW x AS SELECT (pair).* FROM p",
        "CREATE VIEW x AS SELECT p.* FROM p",
        "CREATE VIEW x AS SELECT public.t.a, t.b FROM public.t",
        "CREATE VIEW x AS SELECT b AS a FROM t ORDER BY a",
        "CREATE VIEW x AS SELECT count(*) FILTER (WHERE a > 1), percentile_cont(0.5) WITHIN GROUP (ORDER BY a) FROM t",
        "CREATE VIEW x AS SELECT ctid, xmin, tableoid::regclass AS r FROM t",
        "CREATE VIEW x AS SELECT * FROM pg_catalog.pg_class",
        "CREATE VIEW x AS SELECT relname FROM pg_class",
        "CREATE VIEW x AS SELECT table_name FROM information_schema.tables",
        "CREATE VIEW x WITH (security_barrier, security_invoker = off, check_option = local) AS SELECT * FROM t",
        "CREATE VIEW x AS SELECT * FROM t WHERE a > 1 WITH CASCADED CHECK OPTION",
        "CREATE VIEW x AS SELECT a FROM t FOR UPDATE",
        "CREATE VIEW y AS SELECT * FROM t; CREATE VIEW x AS SELECT y.a, z.b FROM y JOIN t z USING (a)",
        "CREATE VIEW x AS SELECT a, b FROM t; COMMENT ON VIEW x IS 'v'; COMMENT ON COLUMN x.a IS 'c'",
        "CREATE OR REPLACE VIEW x AS SELECT 1",
        "CREATE VIEW x AS SELECT * FROM t; CREATE TABLE s (LIKE x)",
        "CREATE VIEW x AS SELECT * FROM t; CREATE TABLE s (r x)",
        "CREATE VIEW x AS SELECT 1 AS \"a b\", 2 AS \"select\"",
        "CREATE MATERIALIZED VIEW x AS SELECT * FROM t",
        "CREATE MATERIALIZED VIEW IF NOT EXISTS x AS SELECT * FROM t",
        "CREATE MATERIALIZED VIEW x (k) USING heap WITH (fillfactor = 70) TABLESPACE pg_default AS SELECT a, b FROM t WITH NO DATA",
        "CREATE MATERIALIZED VIEW x AS SELECT a, b FROM t WITH DATA; CREATE UNIQUE INDEX ON x (a); CREATE INDEX i ON x (lower(b)) WHERE a > 1",
        "CREATE MATERIALIZED VIEW x AS SELECT a, b FROM t; COMMENT ON MATERIALIZED VIEW x IS 'v'; COMMENT ON COLUMN x.a IS 'c'",
        "CREATE MATERIALIZED VIEW y AS SELECT a FROM t; CREATE MATERIALIZED VIEW x AS SELECT * FROM y; CREATE VIEW z AS SELECT * FROM x",
        "CREATE MATERIALIZED VIEW x AS SELECT a, b FROM t; CREATE TABLE s (LIKE x)",
        "CREATE MATERIALIZED VIEW x AS VALUES (1)",
    ];

    private static readonly (string Script, string Code, string SqlState)[] Invalid =
    [
        ("CREATE VIEW x AS SELECT a FROM nothing", "PGDT2014", PostgresErrorCodes.UndefinedTable),
        ("CREATE VIEW x AS SELECT a FROM nothing.t", "PGDT2014", PostgresErrorCodes.UndefinedTable),
        ("CREATE VIEW x AS SELECT nothing FROM t", "PGDT2036", PostgresErrorCodes.UndefinedColumn),
        ("CREATE VIEW x AS SELECT t.nothing FROM t", "PGDT2036", PostgresErrorCodes.UndefinedColumn),
        ("CREATE VIEW x AS SELECT a FROM t WHERE nothing > 1", "PGDT2036", PostgresErrorCodes.UndefinedColumn),
        ("CREATE VIEW x AS SELECT a FROM t ORDER BY nothing", "PGDT2036", PostgresErrorCodes.UndefinedColumn),
        ("CREATE VIEW x AS SELECT count(*) FROM t GROUP BY nothing", "PGDT2036", PostgresErrorCodes.UndefinedColumn),
        ("CREATE VIEW x AS SELECT k FROM (SELECT a FROM t) q", "PGDT2036", PostgresErrorCodes.UndefinedColumn),
        ("CREATE VIEW x AS SELECT a FROM t WHERE EXISTS (SELECT FROM u WHERE u.nothing = t.a)", "PGDT2036", PostgresErrorCodes.UndefinedColumn),
        ("CREATE VIEW x AS WITH q AS (SELECT a FROM t) SELECT b FROM q", "PGDT2036", PostgresErrorCodes.UndefinedColumn),
        ("CREATE VIEW x AS SELECT * FROM t JOIN p USING (a)", "PGDT2036", PostgresErrorCodes.UndefinedColumn),
        ("CREATE VIEW x AS SELECT b AS k FROM t WHERE k = 'a'", "PGDT2036", PostgresErrorCodes.UndefinedColumn),
        ("CREATE VIEW x AS SELECT a FROM t, u", "PGDT2035", PostgresErrorCodes.AmbiguousColumn),
        ("CREATE VIEW x AS SELECT t.a FROM t JOIN u ON a = 1", "PGDT2035", PostgresErrorCodes.AmbiguousColumn),
        ("CREATE VIEW x AS SELECT 1 FROM t, t", "PGDT2037", PostgresErrorCodes.DuplicateAlias),
        ("CREATE VIEW x AS SELECT 1 FROM t AS q JOIN u AS q ON true", "PGDT2037", PostgresErrorCodes.DuplicateAlias),
        ("CREATE VIEW x AS SELECT a FROM t UNION SELECT a, d FROM u", "PGDT2038", PostgresErrorCodes.SyntaxError),
        ("CREATE VIEW x AS VALUES (1, 2), (3)", "PGDT2038", PostgresErrorCodes.SyntaxError),
        ("CREATE VIEW x AS SELECT q.k FROM (SELECT a FROM t) AS q (k, l)", "PGDT2039", PostgresErrorCodes.InvalidColumnReference),
        ("CREATE VIEW x (k, l) AS SELECT a FROM t", "PGDT2039", PostgresErrorCodes.SyntaxError),
        ("CREATE VIEW x AS SELECT 1 FROM u AS q (k, l, m, n)", "PGDT2039", PostgresErrorCodes.InvalidColumnReference),
        ("CREATE VIEW x AS SELECT t.a, u.a FROM t, u", "PGDT2040", PostgresErrorCodes.DuplicateColumn),
        ("CREATE VIEW x AS SELECT * FROM t, u", "PGDT2040", PostgresErrorCodes.DuplicateColumn),
        ("CREATE VIEW x (k, k) AS SELECT a, b FROM t", "PGDT2040", PostgresErrorCodes.DuplicateColumn),
        ("CREATE MATERIALIZED VIEW x AS SELECT a, a FROM t", "PGDT2040", PostgresErrorCodes.DuplicateColumn),
        ("CREATE VIEW x AS SELECT a FROM t WHERE count(*) > 1", "PGDT2041", PostgresErrorCodes.GroupingError),
        ("CREATE VIEW x AS SELECT t.a FROM t JOIN u ON max(t.a) = 1", "PGDT2041", PostgresErrorCodes.GroupingError),
        ("CREATE VIEW x AS SELECT a FROM t ORDER BY 2", "PGDT2042", PostgresErrorCodes.InvalidColumnReference),
        ("CREATE VIEW x AS SELECT a FROM t GROUP BY 3", "PGDT2042", PostgresErrorCodes.InvalidColumnReference),
        ("CREATE VIEW x AS SELECT *", "PGDT2043", PostgresErrorCodes.SyntaxError),
        ("CREATE VIEW x AS WITH q AS (DELETE FROM t RETURNING a) SELECT * FROM q", "PGDT2044", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE VIEW x AS SELECT q.a FROM t", "PGDT2045", PostgresErrorCodes.UndefinedTable),
        ("CREATE VIEW x AS SELECT t.a FROM t AS q", "PGDT2045", PostgresErrorCodes.UndefinedTable),
        ("CREATE VIEW x AS SELECT q.* FROM t", "PGDT2045", PostgresErrorCodes.UndefinedTable),
        ("CREATE VIEW x AS SELECT l.d FROM t, (SELECT u.d FROM u WHERE u.a = t.a) l", "PGDT2045", PostgresErrorCodes.UndefinedTable),
        ("CREATE VIEW x AS SELECT nothing(a) FROM t", "PGDT2011", PostgresErrorCodes.UndefinedFunction),
        ("CREATE VIEW x AS SELECT a::nothing FROM t", "PGDT2010", PostgresErrorCodes.UndefinedObject),
        ("CREATE VIEW x AS SELECT ROW(1, 2) AS r", "PGDT2047", PostgresErrorCodes.InvalidTableDefinition),
        ("CREATE MATERIALIZED VIEW x AS SELECT array_agg((a, b)) AS r FROM t", "PGDT2047", PostgresErrorCodes.InvalidTableDefinition),
        ("CREATE VIEW nothing.x AS SELECT 1", "PGDT2005", PostgresErrorCodes.InvalidSchemaName),
        ("CREATE VIEW t AS SELECT 1", "PGDT2002", PostgresErrorCodes.DuplicateTable),
        ("CREATE VIEW x AS SELECT 1; CREATE MATERIALIZED VIEW x AS SELECT 1", "PGDT2002", PostgresErrorCodes.DuplicateTable),
        ("CREATE VIEW x WITH (nothing = 1) AS SELECT 1", "PGDT1045", PostgresErrorCodes.InvalidParameterValue),
        ("CREATE VIEW x WITH (security_barrier = maybe) AS SELECT 1", "PGDT1045", PostgresErrorCodes.InvalidParameterValue),
        ("CREATE VIEW x WITH (check_option = maybe) AS SELECT * FROM t", "PGDT1045", PostgresErrorCodes.InvalidParameterValue),
        ("CREATE VIEW x AS SELECT a FROM t; CREATE INDEX ON x (a)", "PGDT2008", PostgresErrorCodes.WrongObjectType),
        ("CREATE VIEW x AS SELECT a FROM t; CREATE TABLE s (a int REFERENCES x (a))", "PGDT2018", PostgresErrorCodes.WrongObjectType),
        ("CREATE MATERIALIZED VIEW x AS SELECT a FROM t; CREATE INDEX ON x (b)", "PGDT2012", PostgresErrorCodes.UndefinedColumn),
        ("CREATE VIEW x AS SELECT a FROM t; COMMENT ON COLUMN x.b IS 'c'", "PGDT2003", PostgresErrorCodes.UndefinedColumn),
        ("CREATE VIEW x AS SELECT a FROM t; COMMENT ON MATERIALIZED VIEW x IS 'c'", "PGDT2003", PostgresErrorCodes.WrongObjectType),
        ("CREATE VIEW x AS SELECT a INTO s FROM t", "PGDT1021", PostgresErrorCodes.FeatureNotSupported),
        ("CREATE MATERIALIZED VIEW x WITH (nothing = 1) AS SELECT 1", "PGDT1035", PostgresErrorCodes.InvalidParameterValue),
        ("CREATE VIEW x AS SELECT z.k FROM jsonb_to_recordset('[]') AS z", "PGDT2046", PostgresErrorCodes.SyntaxError),
    ];

    private static readonly (string Script, string Code)[] Strict =
    [
        // Nothing of another session can be used.
        ("CREATE TEMP VIEW x AS SELECT 1", "PGDT1008"),

        // PGDT does not manage it.
        ("CREATE VIEW x AS SELECT a FROM t; ALTER VIEW x ALTER COLUMN a SET DEFAULT 1", "PGDT1016"),

        // A script describes what the database has in the end.
        ("CREATE VIEW x AS SELECT a FROM t; ALTER VIEW x SET (security_barrier)", "PGDT1015"),
        ("CREATE MATERIALIZED VIEW x AS SELECT a FROM t; REFRESH MATERIALIZED VIEW x", "PGDT1005"),
    ];

    [Theory]
    [PostgresVersionData]
    public Task PGDT_and_PostgreSQL_agree(int version) => Oracle.AgreeAsync(
        postgres, version, Valid.Select(script => Tables + script), Invalid.Select(item => (Tables + item.Script, item.Code, item.SqlState)), Strict.Select(item => (Tables + item.Script, item.Code)));
}
