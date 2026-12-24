using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;

namespace PGDT.Comparison.Tests;

public sealed class NormalizerTests(PostgresFixture postgres)
{
    [Theory, UnitTest]
    [InlineData("int4", "integer")]
    [InlineData("INT", "integer")]
    [InlineData("pg_catalog.int8", "bigint")]
    [InlineData("varchar(10)", "character varying(10)")]
    [InlineData("varchar", "character varying")]
    [InlineData("char", "character(1)")]
    [InlineData("bpchar", "bpchar")]
    [InlineData("decimal(10, 2)", "numeric(10,2)")]
    [InlineData("numeric(10)", "numeric(10,0)")]
    [InlineData("numeric", "numeric")]
    [InlineData("_int4", "integer[]")]
    [InlineData("timestamptz", "timestamp with time zone")]
    [InlineData("timestamptz(3)", "timestamp(3) with time zone")]
    [InlineData("time(3)", "time(3) without time zone")]
    [InlineData("int4[]", "integer[]")]
    [InlineData("int ARRAY", "integer[]")]
    [InlineData("int[3][3]", "integer[]")]
    [InlineData("interval day to second (3)", "interval day to second(3)")]
    [InlineData("interval year", "interval year")]
    [InlineData("interval(3)", "interval(3)")]
    [InlineData("bit(3)", "bit(3)")]
    [InlineData("\"char\"", "\"char\"")]
    [InlineData("App.Status", "app.status")]
    [InlineData("\"App\".\"Status\"", "\"App\".\"Status\"")]
    [InlineData("public.geometry(Point, 4326)", "public.geometry(point,4326)")]
    [InlineData("not a type", "not a type")]
    public void Types_have_one_name(string type, string expected) => TypeNameNormalizer.Normalize(type).Should().Be(expected);

    [Theory, UnitTest]
    [InlineData("a+b", "((a) + (b))")]
    [InlineData("/* why */ A = 1", "a=1 -- because")]
    [InlineData("a + b * c", "a + (b * c)")]
    [InlineData("x::int4", "CAST(x AS integer)")]
    [InlineData("(a and b) and c", "a AND (b AND c)")]
    [InlineData("a BETWEEN 1 AND 3", "((a >= 1) AND (a <= 3))")]
    [InlineData("a NOT BETWEEN 1 AND 3", "((a < 1) OR (a > 3))")]
    [InlineData("a IN (1, 2)", "(a = ANY (ARRAY[1, 2]))")]
    [InlineData("a NOT IN (1, 2)", "(a <> ALL (ARRAY[1, 2]))")]
    [InlineData("a LIKE b", "(a ~~ b)")]
    [InlineData("a NOT ILIKE b", "(a !~~* b)")]
    [InlineData("-1", "'-1'::integer")]
    [InlineData("pg_catalog.lower(a)", "lower(a)")]
    [InlineData("a != b", "a <> b")]
    [InlineData("SELECT a FROM t", " select a\nfrom t ;")]
    public void Expressions_that_mean_the_same_are_equal(string left, string right)
    {
        ExpressionNormalizer.Compare(left, right).Should().Be(ComparisonResult.Equal);
        SqlTree.Parse(left)!.GetHashCode().Should().Be(SqlTree.Parse(right)!.GetHashCode());
    }

    [Theory, UnitTest]
    [InlineData("a + 1", "a + 2")]
    [InlineData("a + 1", "a - 1")]
    [InlineData("a + 1", "b + 1")]
    [InlineData("lower(a)", "upper(a)")]
    [InlineData("'x'", "'y'")]
    [InlineData("a::text = 'x'::text", "a = 'y'::text")]
    [InlineData("true", "false")]
    [InlineData("1.5", "'2.5'::numeric")]
    [InlineData("3000000000", "'-3000000000'::bigint")]
    [InlineData("t.a", "t.b")]
    [InlineData("SELECT a FROM t", "SELECT b FROM t")]
    [InlineData("a", "a + 0")]
    [InlineData("1", "random()")]
    [InlineData("upper(a)", "a")]
    [InlineData("a || b", "a || b || b")]
    [InlineData("nextval('s'::regclass)", "nextval('t'::regclass)")]
    [InlineData("'{\"a\":1}'::jsonb", "'{\"a\":2}'::jsonb")]
    public void A_name_or_a_constant_that_changed_is_a_difference(string left, string right) =>
        ExpressionNormalizer.Compare(left, right).Should().Be(ComparisonResult.Different);

    [Theory, UnitTest]
    [InlineData("'{\"b\":1,\"a\":[1, 2]}'::jsonb", "'{\"a\": [1, 2], \"b\": 1}'::jsonb")]
    [InlineData("'pg_catalog.pg_class'::regclass", "'pg_class'::regclass")]
    public void Some_types_have_one_way_to_write_a_value(string left, string right) =>
        ExpressionNormalizer.Compare(left, right).Should().Be(ComparisonResult.Equal);

    [Theory, UnitTest]
    [InlineData("a = 'x'", "(a = 'x'::text)")]
    [InlineData("'2020-1-1'::date", "'2020-01-01'::date")]
    [InlineData("t.a", "a")]
    [InlineData("a > '2020-1-1'", "a > '2020-01-01 00:00:00'::timestamp without time zone")]
    [InlineData("SELECT * FROM t", "SELECT a FROM t")]
    [InlineData("a BETWEEN SYMMETRIC 1 AND b", "(a >= 1 AND a <= b) OR (a >= b AND a <= 1)")]
    [InlineData("CASE WHEN a THEN 1 END", "CASE WHEN a THEN 1 ELSE NULL::integer END")]
    [InlineData("int4(a)", "a::integer")]
    [InlineData("t IS NULL", "t.* IS NULL")]
    [InlineData("a NEW SYNTAX", "a")]
    [InlineData("x IN ('a ', 'b')", "x = ANY (ARRAY['a ', 'b'])")]
    [InlineData("x IN (y, 1)", "x = ANY (ARRAY[y, 1])")]
    public void What_only_a_database_can_tell_is_unverifiable(string left, string right)
    {
        ExpressionNormalizer.Compare(left, right).Should().Be(ComparisonResult.Unverifiable);
        ExpressionNormalizer.Compare(right, left).Should().Be(ComparisonResult.Unverifiable);
    }

    [Fact, UnitTest]
    public void Casts_can_be_transparent()
    {
        ExpressionNormalizer.Compare("a = 'x' AND b", "((a)::text = 'x'::text) AND b", castsAreTransparent: true).Should().Be(ComparisonResult.Equal);
        ExpressionNormalizer.Compare("a = 'x'", "a = 'y'::text", castsAreTransparent: true).Should().Be(ComparisonResult.Unverifiable);
        ExpressionNormalizer.Compare("a IN ('x', 'y')", "a = ANY (ARRAY['x'::text, 'y'::text])", castsAreTransparent: true).Should().Be(ComparisonResult.Equal);
        ExpressionNormalizer.Compare("a::varchar", "(a::varchar)::text", castsAreTransparent: true).Should().Be(ComparisonResult.Equal);
        ExpressionNormalizer.Compare("a::numeric(10,2)", "a::numeric(10,3)", castsAreTransparent: true).Should().NotBe(ComparisonResult.Equal);
        ExpressionNormalizer.Compare("a::interval year", "a::interval month", castsAreTransparent: true).Should().NotBe(ComparisonResult.Equal);
    }

    [Theory, UnitTest]
    [InlineData("1, 2")]
    [InlineData("1 FROM t")]
    [InlineData("a AS b")]
    [InlineData("1); SELECT (2")]
    [InlineData("")]
    public void Only_one_expression_is_read(string sql) => SqlTree.Parse(sql).Should().BeNull();

    /// <summary>What PostgreSQL makes of an expression is never called a difference.</summary>
    [Theory, PostgresVersionData, IntegrationTest]
    public async Task The_server_does_not_make_differences(int version)
    {
        var token = TestContext.Current.CancellationToken;
        string[] same =
        [
            "n BETWEEN 1 AND 3", "n NOT BETWEEN 1 AND 3", "n IN (1, 2, 3)", "n NOT IN (1, 2)", "n + 1 * 2 > 0 AND n < 5 AND b", "NOT b OR n IS NULL",
            "n > -1", "coalesce(n, 0) = 0", "CASE WHEN b THEN 1 ELSE 2 END = n", "lower(m) = upper(m)", "n IS DISTINCT FROM 1", "b IS NOT TRUE",
            "nullif(n, 1) IS NOT NULL", "greatest(n, 2) = 2", "d < CURRENT_DATE", "d < now()", "a[1] = n", "a @> ARRAY[1]", "n = ANY (a)", "m COLLATE \"C\" < m",
        ];
        string[] unknown =
        [
            "n::text = m::text", "extract(year FROM d) > n", "m = 'x'", "m LIKE 'a%'", "m IN ('x', 'y')", "d > '2020-1-1'", "d > date '2020-1-1'", "n = 1.50", "m ~ '^a'", "length(trim(m)) > 0", "substring(m from 1 for 2) = m",
            "n::bigint = 5", "d + interval '1 day' > d", "position('a' in m) > 0", "m SIMILAR TO 'a'", "(n, 1) = (1, n)", "d AT TIME ZONE 'UTC' > d", "overlay(m placing 'a' from 1) = m",
        ];
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync("CREATE TABLE t (n int, m text, b boolean, d timestamp, a int[])", token);

        var results = new List<string>();
        foreach (var expression in same.Concat(unknown))
        {
            await database.ExecuteAsync($"ALTER TABLE t DROP CONSTRAINT IF EXISTS c; ALTER TABLE t ADD CONSTRAINT c CHECK ({expression})", token);
            var stored = await database.ScalarAsync<string>("SELECT pg_get_expr(conbin, conrelid) FROM pg_constraint WHERE conname = 'c'", token);
            var result = ExpressionNormalizer.Compare(expression, stored!);
            if (result == ComparisonResult.Different || (result == ComparisonResult.Unverifiable && same.Contains(expression)))
            {
                results.Add($"{result}: {expression} / {stored}");
            }
        }

        results.Should().BeEmpty();
    }

    /// <summary>A thread of .NET has little stack on Windows, and code that is not optimised yet needs a lot.</summary>
    [Fact, UnitTest]
    public void Deep_expressions_do_not_need_a_large_stack()
    {
        var (left, right) = (Deep("a"), Deep("b"));
        ComparisonResult[] results = [];

        var thread = new Thread(
            () => results =
            [
                ExpressionNormalizer.Compare(left, left), ExpressionNormalizer.Compare(left, right), ExpressionNormalizer.Compare(left, right, castsAreTransparent: true),
            ],
            maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();

        results.Should().Equal(ComparisonResult.Equal, ComparisonResult.Different, ComparisonResult.Different);

        static string Deep(string last) => string.Concat(Enumerable.Repeat("1 + (", 200)) + last + new string(')', 200);
    }
}
