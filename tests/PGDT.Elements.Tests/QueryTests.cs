using PGDT.Comparison;
using PGDT.Compilation;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Elements.Tables;
using PGDT.Text;

namespace PGDT.Elements.Tests;

/// <summary>What PGDT understands of a query without any server.</summary>
[UnitTest]
public class QueryTests
{
    private const string Tables = """
        CREATE TYPE pair AS (x int, y text);
        CREATE TYPE mood AS ENUM ('sad', 'fine');
        CREATE TABLE t (a int PRIMARY KEY, b text, c timestamptz, n int[], v varchar(9), m numeric(10, 2), p pair, e mood);
        CREATE TABLE u (a bigint, d date, w text);

        """;

    [Theory]
    [InlineData("SELECT * FROM u", "a bigint, d date, w text")]
    [InlineData("SELECT u.*, b FROM t, u", "a bigint, d date, w text, b text")]
    [InlineData("SELECT * FROM t JOIN u USING (a)", "a bigint, b text, c timestamp with time zone, n integer[], v character varying(9), m numeric(10,2), p public.pair, e public.mood, d date, w text")]
    [InlineData("SELECT (p).*, (p).y AS other FROM t", "x integer, y text, other text")]
    [InlineData("SELECT a + 1, a::text, count(*), sum(a), upper(b) FROM t GROUP BY a, b", "?column? integer, a text, count bigint, sum bigint, upper text")]
    [InlineData("SELECT n[1], n AS n2, array_agg(b) FROM t GROUP BY n", "n integer, n2 integer[], array_agg text[]")]
    [InlineData("SELECT 'x', NULL AS y, 1.5 AS z, true AS t, DATE '2020-01-01'", "?column? text, y text, z numeric, t boolean, date date")]
    [InlineData("SELECT CASE WHEN a > 1 THEN 1 ELSE 2.5 END, coalesce(v, b), greatest(a, 2) FROM t", "case numeric, coalesce character varying, greatest integer")]
    [InlineData("SELECT a FROM t UNION ALL SELECT a FROM u", "a bigint")]
    [InlineData("VALUES (1, 'a'), (2.5, NULL)", "column1 numeric, column2 text")]
    [InlineData("SELECT q.k, l FROM (SELECT a, b FROM t) AS q (k, l)", "k integer, l text")]
    [InlineData("WITH q (k) AS (SELECT d FROM u) SELECT * FROM q", "k date")]
    [InlineData("SELECT g, o FROM generate_series(1, 3) WITH ORDINALITY AS s (g, o)", "g integer, o bigint")]
    [InlineData("SELECT (SELECT max(d) FROM u), EXISTS (SELECT FROM u), ARRAY(SELECT a FROM t)", "max date, exists boolean, array integer[]")]
    [InlineData("SELECT t FROM t", "t public.t")]
    [InlineData("SELECT (u).*, (t).p.y FROM u, t", "a bigint, d date, w text, y text")]
    [InlineData("SELECT (s).*, (s.*).k AS l FROM (SELECT a AS k, v FROM t) s", "k integer, v character varying(9), l integer")]
    [InlineData("SELECT (jsonb_populate_record(NULL::u, '{}')).*", "a bigint, d date, w text")]
    [InlineData("SELECT r.* FROM t, jsonb_populate_record(NULL::u, b::jsonb) r", "a bigint, d date, w text")]
    [InlineData("SELECT (aclexplode(relacl)).* FROM pg_class", "grantor oid, grantee oid, privilege_type text, is_grantable boolean")]
    [InlineData("SELECT ARRAY[v] AS a, ARRAY[v, 'x'] AS b, nullif(m, 0) AS c, nullif(v, '') AS d, -2147483648 AS e, ARRAY(SELECT v FROM t) AS f FROM t", "a character varying(9)[], b character varying[], c numeric(10,2), d text, e integer, f character varying(9)[]")]
    public void The_columns_come_from_the_query(string query, string expected)
    {
        var view = Compile(query).Find(new("view", new("public", "x")))!;

        string.Join(", ", view.Children.OrderBy(column => column.Get(ColumnKind.Position)).Select(column => $"{column.Id.Name.Name} {column.Get(ColumnKind.Type)}")).Should().Be(expected);
    }

    [Theory]
    [InlineData("SELECT a, b FROM t", "SELECT t.a, t.b FROM public.t")]
    [InlineData("SELECT a AS k FROM t", "SELECT z.a AS k FROM t AS z")]
    [InlineData("SELECT * FROM u", "SELECT a, d, w FROM u")]
    [InlineData("SELECT z.k FROM t AS z (k)", "SELECT a AS k FROM t")]
    [InlineData("SELECT t.b FROM t, u WHERE t.a = u.a", "SELECT x1.b FROM t x1, u x2 WHERE x1.a = x2.a")]
    [InlineData("SELECT b FROM t WHERE b = 'x'", "SELECT b FROM t WHERE (b = 'x'::text)")]
    [InlineData("SELECT b FROM t ORDER BY 1", "SELECT b FROM t ORDER BY b")]
    [InlineData("SELECT lower(b) AS l FROM t GROUP BY 1", "SELECT lower(b) AS l FROM t GROUP BY (lower(b))")]
    [InlineData("SELECT b FROM t WHERE a BETWEEN 1 AND 3", "SELECT b FROM t WHERE ((a >= 1) AND (a <= 3))")]
    [InlineData("SELECT b FROM t WHERE jsonb_path_exists(b::jsonb, '$.a')", "SELECT b FROM t WHERE jsonb_path_exists((b)::jsonb, '$.\"a\"'::jsonpath)")]
    [InlineData("WITH q AS (SELECT a FROM t) SELECT a FROM q", "WITH z AS (SELECT t.a FROM t) SELECT z.a FROM z")]
    [InlineData("SELECT count(s) AS k, count(*) FILTER (WHERE s IS NULL) AS n FROM (SELECT a AS k FROM t) s", "SELECT count(s.*) AS k, count(*) FILTER (WHERE s.* IS NULL) AS n FROM (SELECT a AS l FROM t) s")]
    [InlineData("SELECT row_to_json(z) AS k FROM t z (k)", "SELECT row_to_json(t) AS k FROM t")]
    [InlineData("SELECT g AS k FROM generate_series(1, 2) g (k)", "SELECT k FROM generate_series(1, 2) g (k)")]
    [InlineData("SELECT a, b FROM t GROUP BY GROUPING SETS ((a, b)), ()", "SELECT a, b FROM t GROUP BY a, b")]
    [InlineData("SELECT DISTINCT ON (a, b) a, b FROM t ORDER BY b, a", "SELECT DISTINCT ON (b, a) a, b FROM t ORDER BY b, a")]
    [InlineData("SELECT text(a) AS k FROM t", "SELECT a::text AS k FROM t")]
    [InlineData("SELECT n[1:2][1] AS k FROM t", "SELECT n[1:2][1:1] AS k FROM t")]
    [InlineData("SELECT a FROM t WHERE b IS DISTINCT FROM NULL", "SELECT a FROM t WHERE b IS NOT NULL")]
    [InlineData("SELECT jsonb_path_exists(b::jsonb, 'lax $.a') AS k FROM t", "SELECT jsonb_path_exists(b::jsonb, '$.\"a\"') AS k FROM t")]
    [InlineData("SELECT 'int4'::regtype AS k", "SELECT 'integer'::regtype AS k")]
    [InlineData("SELECT xmlconcat('<a/>') AS k", "SELECT xmlconcat('<a/>'::xml) AS k")]
    public void The_same_query_can_be_written_in_several_ways(string left, string right) => Compare(left, right).Should().Be("equal");

    // A false "equal" is the worst answer: a deployment would leave the old query for ever.
    [Theory]
    [InlineData("SELECT a AS k FROM t", "SELECT a + 0 AS k FROM t")]
    [InlineData("SELECT t.b FROM t JOIN u ON t.a = u.a", "SELECT t.b FROM t LEFT JOIN u ON t.a = u.a")]
    [InlineData("SELECT t.a FROM t JOIN u USING (a)", "SELECT t.a FROM t, u")]
    [InlineData("SELECT x.b FROM t x JOIN t y ON x.a = y.a", "SELECT y.b FROM t x JOIN t y ON x.a = y.a")]
    [InlineData("SELECT b AS k FROM t", "SELECT v::text AS k FROM t")]
    [InlineData("SELECT b FROM t", "SELECT DISTINCT b FROM t")]
    [InlineData("SELECT b FROM t ORDER BY b", "SELECT b FROM t ORDER BY b DESC")]
    [InlineData("SELECT b FROM t ORDER BY b", "SELECT b FROM t ORDER BY a")]
    [InlineData("SELECT b FROM t LIMIT 1", "SELECT b FROM t LIMIT 2")]
    [InlineData("SELECT b FROM t WHERE a > 1", "SELECT b FROM t WHERE a >= 1")]
    [InlineData("SELECT b FROM t WHERE a = 1 AND b = 'x'", "SELECT b FROM t WHERE a = 1 OR b = 'x'")]
    [InlineData("SELECT b FROM t UNION SELECT w FROM u", "SELECT b FROM t UNION ALL SELECT w FROM u")]
    [InlineData("SELECT b FROM t EXCEPT SELECT w FROM u", "SELECT w AS b FROM u EXCEPT SELECT b FROM t")]
    [InlineData("SELECT count(b) AS k FROM t", "SELECT count(DISTINCT b) AS k FROM t")]
    [InlineData("SELECT count(b) AS k FROM t", "SELECT count(b) FILTER (WHERE a > 1) AS k FROM t")]
    [InlineData("SELECT rank() OVER (ORDER BY a) AS k FROM t", "SELECT rank() OVER (ORDER BY a DESC) AS k FROM t")]
    [InlineData("SELECT sum(a) OVER (ORDER BY a ROWS 1 PRECEDING) AS k FROM t", "SELECT sum(a) OVER (ORDER BY a ROWS 2 PRECEDING) AS k FROM t")]
    [InlineData("SELECT b, count(*) AS n FROM t GROUP BY b", "SELECT b, count(*) AS n FROM t GROUP BY ROLLUP (b)")]
    [InlineData("SELECT b FROM t GROUP BY b HAVING count(*) > 1", "SELECT b FROM t GROUP BY b HAVING count(*) > 2")]
    [InlineData("SELECT DISTINCT ON (b) b, a FROM t ORDER BY b, a", "SELECT DISTINCT ON (b, a) b, a FROM t ORDER BY b, a")]
    [InlineData("SELECT b FROM t FOR UPDATE", "SELECT b FROM t")]
    [InlineData("SELECT b FROM t WHERE a IN (SELECT a FROM u)", "SELECT b FROM t WHERE a NOT IN (SELECT a FROM u)")]
    [InlineData("SELECT b FROM t WHERE EXISTS (SELECT FROM u WHERE u.a = t.a)", "SELECT b FROM t WHERE EXISTS (SELECT FROM u WHERE u.a = u.a)")]
    [InlineData("WITH q AS MATERIALIZED (SELECT a FROM t) SELECT a FROM q", "WITH q AS NOT MATERIALIZED (SELECT a FROM t) SELECT a FROM q")]
    [InlineData("SELECT b FROM t TABLESAMPLE system (10)", "SELECT b FROM t TABLESAMPLE system (20)")]
    [InlineData("SELECT b FROM ONLY t", "SELECT b FROM t")]
    [InlineData("SELECT b FROM t OFFSET 1", "SELECT b FROM t")]
    [InlineData("SELECT b FROM t FETCH FIRST 1 ROW ONLY", "SELECT b FROM t ORDER BY a FETCH FIRST 1 ROW WITH TIES")]
    [InlineData("SELECT t.b FROM t, LATERAL (SELECT 1 FROM u WHERE u.a = t.a) z", "SELECT t.b FROM t, LATERAL (SELECT 1 FROM u WHERE u.a > t.a) z")]
    [InlineData("SELECT a FROM u", "SELECT a FROM (SELECT a FROM u LIMIT 1) z")]
    [InlineData("SELECT g FROM generate_series(1, 3) g", "SELECT g FROM generate_series(1, 4) g")]
    [InlineData("SELECT b FROM t WHERE e = 'sad'", "SELECT b FROM t WHERE e = 'fine'")]
    [InlineData("SELECT json_agg(s) AS k FROM (SELECT a, b AS x FROM t) s", "SELECT json_agg(s) AS k FROM (SELECT a, b AS y FROM t) s")]
    [InlineData("SELECT to_json(s) AS k FROM (SELECT a, b FROM t) s (x, y)", "SELECT to_json(s) AS k FROM (SELECT a, b FROM t) s (x, z)")]
    [InlineData("WITH c AS (SELECT a AS x FROM t) SELECT to_json(c) AS k FROM c", "WITH c AS (SELECT a AS y FROM t) SELECT to_json(c) AS k FROM c")]
    [InlineData("WITH c (x) AS (SELECT a FROM t) SELECT to_json(c) AS k FROM c", "WITH c (y) AS (SELECT a FROM t) SELECT to_json(c) AS k FROM c")]
    [InlineData("SELECT to_json(s) AS k FROM (VALUES (1)) s (x)", "SELECT to_json(s) AS k FROM (VALUES (1)) s (y)")]
    [InlineData("SELECT to_json(s) AS k FROM (SELECT a AS x FROM t UNION SELECT 1) s", "SELECT to_json(s) AS k FROM (SELECT a AS y FROM t UNION SELECT 1) s")]
    [InlineData("SELECT to_json(j) AS k FROM (t JOIN u USING (a)) j (x)", "SELECT to_json(j) AS k FROM (t JOIN u USING (a)) j (y)")]
    [InlineData("SELECT to_json(e) AS k FROM jsonb_each('{}') e (x, y)", "SELECT to_json(e) AS k FROM jsonb_each('{}') e (x, z)")]
    [InlineData("SELECT array_to_json(array_agg(s)) AS k FROM (SELECT a AS x FROM t) s", "SELECT array_to_json(array_agg(s)) AS k FROM (SELECT a AS y FROM t) s")]
    [InlineData("SELECT to_json((SELECT s FROM (SELECT 1 AS x) s)) AS k", "SELECT to_json((SELECT s FROM (SELECT 1 AS y) s)) AS k")]
    [InlineData("SELECT r.x AS k FROM jsonb_to_record('{}') r (x int)", "SELECT r.y AS k FROM jsonb_to_record('{}') r (y int)")]
    [InlineData("SELECT greatest(a, 1) AS k FROM t", "SELECT least(a, 1) AS k FROM t")]
    [InlineData("SELECT a - (a - 1) AS k FROM t", "SELECT a - a - 1 AS k FROM t")]
    [InlineData("SELECT a FROM t EXCEPT SELECT a FROM u", "SELECT a FROM u EXCEPT SELECT a FROM t")]
    [InlineData("SELECT a FROM u UNION (SELECT a FROM t UNION ALL SELECT a FROM u)", "SELECT a FROM u UNION SELECT a FROM t UNION ALL SELECT a FROM u")]
    [InlineData("SELECT sum(a) OVER (ORDER BY a ROWS 1 PRECEDING) AS k FROM t", "SELECT sum(a) OVER (ORDER BY a GROUPS 1 PRECEDING) AS k FROM t")]
    [InlineData("SELECT sum(a) OVER (ORDER BY a ROWS 1 PRECEDING) AS k FROM t", "SELECT sum(a) OVER (ORDER BY a ROWS 1 PRECEDING EXCLUDE TIES) AS k FROM t")]
    [InlineData("SELECT a, b FROM t GROUP BY GROUPING SETS ((a, b), a)", "SELECT a, b FROM t GROUP BY GROUPING SETS ((a, b), b)")]
    [InlineData("SELECT a, b FROM t GROUP BY ROLLUP (a, b)", "SELECT a, b FROM t GROUP BY CUBE (a, b)")]
    [InlineData("SELECT a, b FROM t GROUP BY ROLLUP (a, b)", "SELECT a, b FROM t GROUP BY ROLLUP ((a, b))")]
    [InlineData("SELECT a FROM t TABLESAMPLE bernoulli (10)", "SELECT a FROM t TABLESAMPLE system (10)")]
    [InlineData("SELECT current_user AS k", "SELECT session_user AS k")]
    [InlineData("SELECT current_date AS k", "SELECT current_timestamp::date AS k")]
    [InlineData("SELECT b COLLATE \"C\" AS k FROM t", "SELECT b AS k FROM t")]
    [InlineData("SELECT b FROM t WHERE jsonb_path_exists(b::jsonb, '$.a')", "SELECT b FROM t WHERE jsonb_path_exists(b::jsonb, '$.b')")]
    [InlineData("SELECT a FROM t WHERE a < ANY (n)", "SELECT a FROM t WHERE a <= ANY (n)")]
    [InlineData("SELECT a FROM t WHERE a < ANY (SELECT a FROM u)", "SELECT a FROM t WHERE a <= ANY (SELECT a FROM u)")]
    [InlineData("SELECT a FROM t WHERE a < ANY (SELECT a FROM u)", "SELECT a FROM t WHERE a < ALL (SELECT a FROM u)")]
    [InlineData("SELECT a FROM t WHERE e IS NULL", "SELECT a FROM t WHERE e IS NOT NULL")]
    [InlineData("SELECT a FROM t WHERE (a > 1) IS TRUE", "SELECT a FROM t WHERE (a > 1) IS NOT FALSE")]
    [InlineData("SELECT DISTINCT ON (a, b) a, b FROM t ORDER BY b, a", "SELECT DISTINCT ON (a) a, b FROM t ORDER BY a, b")]
    [InlineData("SELECT b::char AS k FROM t", "SELECT b::bpchar AS k FROM t")]
    [InlineData("SELECT xmlparse(CONTENT b PRESERVE WHITESPACE) AS k FROM t", "SELECT xmlparse(CONTENT b) AS k FROM t")]
    [InlineData("SELECT xmlroot(xmlparse(CONTENT b), VERSION '1.0') AS k FROM t", "SELECT xmlroot(xmlparse(CONTENT b), VERSION b) AS k FROM t")]
    [InlineData("SELECT a FROM t WHERE a > 1 AND (a < 3 OR a = 5)", "SELECT a FROM t WHERE (a > 1 AND a < 3) OR a = 5")]
    [InlineData("SELECT a FROM t JOIN u USING (a)", "SELECT t.a FROM t JOIN u ON t.a = u.a")]
    [InlineData("SELECT n[:2] AS k FROM t", "SELECT n[2:] AS k FROM t")]
    [InlineData("SELECT -(a + 1) AS k FROM t", "SELECT -a + 1 AS k FROM t")]
    [InlineData("SELECT xmlforest(a AS k) AS k FROM t", "SELECT xmlforest(a AS l) AS k FROM t")]
    [InlineData("SELECT 'text'::regtype AS k", "SELECT 'integer'::regtype AS k")]
    public void Another_query_is_never_the_same(string left, string right) => Compare(left, right).Should().Be("different");

    private static string Compare(string left, string right)
    {
        var result = ModelComparer.Compare(ElementKinds.All, Compile(left), Compile(right));
        return result.Differences.Length > 0 ? "different" : result.Unverifiable.Length > 0 ? "unverifiable" : "equal";
    }

    private static Model Compile(string query)
    {
        var result = ProjectCompilation.Create(ElementKinds.All, new ProjectOptions { PostgresVersion = 18 })
            .WithAddedFiles([KeyValuePair.Create("1.sql", SourceText.From($"{Tables}CREATE VIEW x AS {query}"))]).GetResult(TestContext.Current.CancellationToken);
        result.HasErrors.Should().BeFalse("{0}", string.Join(", ", result.Diagnostics.Select(diagnostic => diagnostic.Code)));
        return result.Model;
    }
}
