using System.Text.Json;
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
    [InlineData("n >= 0.01", "n > (0)::numeric")]
    [InlineData("r <= 99.5", "r <= (100)::double precision")]
    [InlineData("b < 3000000000", "b < 100")]
    [InlineData("z > '2025-01-01'", "z > '2020-01-01 00:00:00+00'::timestamp with time zone")]
    [InlineData("d > '2025-01-01'", "d > '2020-01-01'::date")]
    [InlineData("n IN (2)", "n = (1)::numeric")]
    [InlineData("m > '2.00'", "m > '$1.00'::money")]
    [InlineData("CASE v WHEN 'b' THEN 1 ELSE 2 END", "CASE v WHEN 'a'::text THEN 1 ELSE 2 END")]
    [InlineData("t COLLATE \"POSIX\" > 'a'", "(t COLLATE \"C\") > 'a'::text")]
    [InlineData("e = 'old'", "e = 'new'::app.status")]
    [InlineData("a = '{1,3}'", "a = '{1,2}'::integer[]")]
    [InlineData("b = 't'", "b = false")]
    [InlineData("a <> '{\"{\\\"a\\\":1}\"}'::jsonb[]", "a <> '{\"{\\\"a\\\": 2}\"}'::jsonb[]")]
    [InlineData("a <> '{1 day}'::interval[]", "a <> '{\"2 days\"}'::interval[]")]
    [InlineData("a <> '{a, b}'::text[]", "a <> '{a,\"b c\"}'::text[]")]
    [InlineData("a <> '{null}'::text[]", "a <> '{\"null\"}'::text[]")]
    [InlineData("a IN ('x', 'y')", "a = ANY (ARRAY['x'::text, 'y'::text, 'z'::text])")]
    public void A_name_or_a_constant_that_changed_is_a_difference(string left, string right) =>
        ExpressionNormalizer.Compare(left, right).Should().Be(ComparisonResult.Different);

    [Theory, UnitTest]
    [InlineData("'{\"b\":1,\"a\":[1, 2]}'::jsonb", "'{\"a\": [1, 2], \"b\": 1}'::jsonb")]
    [InlineData("'pg_catalog.pg_class'::regclass", "'pg_class'::regclass")]
    [InlineData("'2020-1-1'::date", "'2020-01-01'::date")]
    [InlineData("'2020-01-01T10:00'::timestamp", "'2020-01-01 10:00:00'::timestamp without time zone")]
    [InlineData("'2020-01-01 10:00Z'::timestamptz", "'2020-01-01 12:00:00+02'::timestamp with time zone")]
    [InlineData("'2020-01-01'::timestamptz", "'2020-01-01 00:00:00+01'::timestamp with time zone")]
    [InlineData("'1 month 2 days 3 hours'::interval", "'1 mon 2 days 03:00:00'::interval")]
    [InlineData("'-90 min'::interval", "'-01:30:00'::interval")]
    [InlineData("'9:30'::time", "'09:30:00'::time without time zone")]
    [InlineData("'1000'::money", "'$1,000.00'::money")]
    [InlineData("'A0EEBC99-9C0B-4EF8-BB6D-6BB9BD380A11'::uuid", "'a0eebc99-9c0b-4ef8-bb6d-6bb9bd380a11'::uuid")]
    [InlineData("'{1, 2, NULL}'::int[]", "'{1,2,NULL}'::integer[]")]
    [InlineData("'1e3'::float8", "'1000'::double precision")]
    [InlineData("B'101'", "'101'::\"bit\"")]
    [InlineData("X'1F'", "'00011111'::\"bit\"")]
    [InlineData("a IN (b, 3)", "(a = b) OR (a = 3)")]
    [InlineData("a IN (3, b, 4)", "(a = ANY (ARRAY[3, 4])) OR (a = b)")]
    [InlineData("a NOT IN (b, 3)", "(a <> b) AND (a <> 3)")]
    [InlineData("a BETWEEN SYMMETRIC 1 AND b", "(a >= 1 AND a <= b) OR (a >= b AND a <= 1)")]
    [InlineData("(a, b) IN ((1, 2), (3, 4))", "((a = 1) AND (b = 2)) OR ((a = 3) AND (b = 4))")]
    [InlineData("int4(a)", "a::integer")]
    public void Some_types_have_one_way_to_write_a_value(string left, string right) =>
        ExpressionNormalizer.Compare(left, right).Should().Be(ComparisonResult.Equal);

    [Theory, UnitTest]
    [InlineData("a = 'x'", "(a = 'x'::text)")]
    [InlineData("t.a", "a")]
    [InlineData("a > '2020-1-1'", "a > '2020-01-01 00:00:00'::timestamp without time zone")]
    [InlineData("SELECT * FROM t", "SELECT a FROM t")]
    [InlineData("CASE WHEN a THEN 1 END", "CASE WHEN a THEN 1 ELSE NULL::integer END")]
    [InlineData("t IS NULL", "t.* IS NULL")]
    [InlineData("a NEW SYNTAX", "a")]
    [InlineData("x IN ('a ', 'b')", "x = ANY (ARRAY['a ', 'b'])")]
    public void What_only_a_database_can_tell_is_unverifiable(string left, string right)
    {
        ExpressionNormalizer.Compare(left, right).Should().Be(ComparisonResult.Unverifiable);
        ExpressionNormalizer.Compare(right, left).Should().Be(ComparisonResult.Unverifiable);
    }

    // What PostgreSQL makes of it with n integer, s smallint, m numeric, d double precision, t text, v character varying,
    // c character, z timestamp with time zone.
    [Theory, UnitTest]
    [InlineData("v = 'x' AND n > 1", "((v)::text = 'x'::text) AND (n > 1)")]
    [InlineData("v IN ('x', 'y')", "(v)::text = ANY ((ARRAY['x'::character varying, 'y'::character varying])::text[])")]
    [InlineData("v IN ('x', 'y')", "(v)::text = ANY (ARRAY[('x'::character varying)::text, ('y'::character varying)::text])")]
    [InlineData("(v)::text <> ALL ((ARRAY['x'::character varying, 'y'::character varying])::text[])", "(v)::text <> ALL (ARRAY[('x'::character varying)::text, ('y'::character varying)::text])")]
    [InlineData("m > 5", "m > (5)::numeric")]
    [InlineData("n > 1.5", "(n)::numeric > 1.5")]
    [InlineData("d > 0.5", "d > (0.5)::double precision")]
    [InlineData("m IN (1, 2)", "m = ANY (ARRAY[(1)::numeric, (2)::numeric])")]
    [InlineData("n * m > d", "(((n)::numeric * m))::double precision > d")]
    [InlineData("length(v) > 2", "length((v)::text) > 2")]
    [InlineData("c || 'x' = t", "((c)::text || 'x'::text) = t")]
    [InlineData("t || 1 = v", "(t || 1) = (v)::text")]
    [InlineData("n + s > m", "((n + s))::numeric > m")]
    [InlineData("v::varchar", "(v)::character varying")]
    [InlineData("a = '{1}'", "a = '{1}'::integer[]")]
    [InlineData("e = 'new' OR e IN ('x', 'y')", "(e = 'new'::app.status) OR (e = ANY (ARRAY['x'::app.status, 'y'::app.status]))")]
    [InlineData("coalesce(n, 0) > d", "(COALESCE(n, 0))::double precision > d")]
    [InlineData("coalesce(m, 0) BETWEEN 1 AND 5", "(COALESCE(m, (0)::numeric) >= (1)::numeric) AND (COALESCE(m, (0)::numeric) <= (5)::numeric)")]
    [InlineData("CASE WHEN v = 'x' THEN 1 ELSE m END > 2", "CASE WHEN ((v)::text = 'x'::text) THEN (1)::numeric ELSE m END > (2)::numeric")]
    [InlineData("v COLLATE \"C\" < t", "((v)::text COLLATE \"C\") < t")]
    [InlineData("v = ANY (ARRAY['x', 'y'])", "(v)::text = ANY (ARRAY['x'::text, 'y'::text])")]
    [InlineData("z > '2020-01-01'", "z > '2020-01-01 00:00:00+00'::timestamp with time zone")]
    [InlineData("z - interval '1 day' > '2020-01-01 10:00'", "(z - '1 day'::interval) > '2020-01-01 10:00:00+00'::timestamp with time zone")]
    [InlineData("t IN ('a')", "t = 'a'::text")]
    [InlineData("v IN (t, 'a')", "((v)::text = t) OR ((v)::text = 'a'::text)")]
    [InlineData("j #>> '{user,id}' = 'a'", "(j #>> '{user,id}'::text[]) = 'a'::text")]
    [InlineData("j #>> '{user,id}'", "j #>> '{user,id}'::text[]")]
    [InlineData("j ->> 'type'", "j ->> 'type'::text")]
    [InlineData("j -> 'type'", "j -> 'type'::text")]
    [InlineData("ci = 'a'", "ci OPERATOR(ext.=) 'a'::ext.citext")]
    [InlineData("pos > 1.5", "(pos)::numeric > 1.5")]
    [InlineData("pos / 2 > 1", "((pos)::integer / 2) > 1")]
    [InlineData("span @> n::float8", "span @> (n)::double precision")]
    [InlineData("spans @> n::float8", "spans @> (n)::double precision")]
    [InlineData("app.span(1, 2) && span", "app.span((1)::double precision, (2)::double precision) && span")]
    [InlineData("lower(span) > 0", "lower(span) > (0)::double precision")]
    [InlineData("(place).city = 'x'", "(place).city = 'x'::text")]
    [InlineData("(place).number > 1.5", "((place).number)::numeric > 1.5")]
    [InlineData("(a)[1] > 1.5", "(a[1])::numeric > 1.5")]
    public void Casts_that_postgresql_adds_do_not_count(string written, string stored)
    {
        ExpressionNormalizer.Compare(written, stored, Types).Should().Be(ComparisonResult.Equal);
        ExpressionNormalizer.Compare(stored, written, Types).Should().Be(ComparisonResult.Equal);
    }

    [Theory, UnitTest]
    [InlineData("n / 2", "(n)::numeric / 2")]
    [InlineData("n / 2", "n / (2)::numeric")]
    [InlineData("m > 5", "(m)::integer > 5")]
    [InlineData("c = 'x'", "(c)::text = 'x'::text")]
    [InlineData("length(c) > 2", "length((c)::text) > 2")]
    [InlineData("v = 'x'", "(v)::character varying(1) = 'x'")]
    [InlineData("n = 5", "(n)::text = '5'")]
    [InlineData("z > '2020-01-01'", "(z)::date > '2020-01-01'")]
    [InlineData("other > 1.5", "(other)::numeric > 1.5")]
    [InlineData("a::numeric(10,2)", "a::numeric(10,3)")]
    [InlineData("a::interval year", "a::interval month")]
    [InlineData("v = 'x'", "v = 'y'::text")]
    [InlineData("a = '{1,2}'", "a = '{1,3}'::integer[]")]
    [InlineData("e = 'new'", "e = 'old'::app.status")]
    [InlineData("(place).number / 2", "((place).number)::numeric / 2")]
    [InlineData("pos / 2", "(pos)::numeric / 2")]
    [InlineData("span @> 1", "span @> (2)::double precision")]
    [InlineData("m = ANY (ARRAY[1.5]::int[])", "m = ANY (ARRAY[1.5])")]
    [InlineData("m <> ALL (ARRAY[1.5, 2]::int[])", "m <> ALL (ARRAY[1.5, 2])")]
    public void Other_casts_count(string left, string right)
    {
        ExpressionNormalizer.Compare(left, right, Types).Should().NotBe(ComparisonResult.Equal);
        ExpressionNormalizer.Compare(right, left, Types).Should().NotBe(ComparisonResult.Equal);
    }

    private static readonly ExpressionTypes Types = new(new Dictionary<string, string>
    {
        ["n"] = "integer",
        ["s"] = "smallint",
        ["m"] = "numeric(10,2)",
        ["d"] = "double precision",
        ["t"] = "text",
        ["v"] = "character varying(5)",
        ["c"] = "character(3)",
        ["z"] = "timestamp with time zone",
        ["a"] = "integer[]",
        ["e"] = "app.status",
        ["j"] = "jsonb",
        ["ci"] = "ext.citext",
        ["pos"] = "app.positive",
        ["span"] = "app.span",
        ["spans"] = "app.spans",
        ["place"] = "app.address",
    })
    {
        BaseOf = type => type == "app.positive" ? "integer" : type,
        RangeOf = type => type switch
        {
            "app.span" => new("double precision", IsMultirange: false),
            "app.spans" => new("app.span", IsMultirange: true),
            _ => null,
        },
        AttributesOf = type => type == "app.address" ? [("city", "text"), ("number", "integer")] : [],
        IsEnum = type => type == "app.status",
    };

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
            "n > -1", "n IN (1)", "n IN (n + 1, 3)", "n NOT IN (1, n * 2, 3)", "m COLLATE \"POSIX\" < m", "(n, 1) = (1, n)", "(n, 1) IN ((1, n), (2, 3))", "coalesce(n, 0) = 0", "CASE WHEN b THEN 1 ELSE 2 END = n", "lower(m) = upper(m)", "n IS DISTINCT FROM 1", "b IS NOT TRUE",
            "nullif(n, 1) IS NOT NULL", "greatest(n, 2) = 2", "d < CURRENT_DATE", "d < now()", "a[1] = n", "a @> ARRAY[1]", "n = ANY (a)", "m COLLATE \"C\" < m",
        ];
        string[] unknown =
        [
            "n::text = m::text", "extract(year FROM d) > n", "m = 'x'", "m LIKE 'a%'", "m IN ('x', 'y')", "d > '2020-1-1'", "d > date '2020-1-1'", "n = 1.50", "m ~ '^a'", "length(trim(m)) > 0", "substring(m from 1 for 2) = m",
            "n::bigint = 5", "d + interval '1 day' > d", "position('a' in m) > 0", "m SIMILAR TO 'a'", "d AT TIME ZONE 'UTC' > d", "overlay(m placing 'a' from 1) = m",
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

    /// <summary>The server reads a constant as a value of its type, and writes it again in its own way.</summary>
    [Theory, PostgresVersionData, IntegrationTest]
    public async Task The_way_the_server_writes_a_constant_is_not_a_difference(int version)
    {
        var token = TestContext.Current.CancellationToken;
        (string Type, string[] Constants)[] types =
        [
            ("jsonb", ["'{\"b\":1,\"a\":2}'", "'{\"a\":1.0e1, \"b\": [1.50, 1e-3]}'", "'{\"a\":1,\"a\":2}'", "'\"\\u0041\"'"]),
            ("json", ["'{\"b\": 1}'"]), ("jsonb[]", ["'{\"{\\\"b\\\":1,\\\"a\\\":2}\"}'", "ARRAY['{\"b\":1,\"a\":2}'::jsonb]"]),
            ("name", [$"'{new string('é', 40)}'", "'a'"]), ("name[]", [$"'{{{new string('a', 70)}}}'"]), ("\"char\"", ["'abc'", "'é'", "''", "'\\101'"]),
            ("bit(3)", ["'101'", "b'101'", "x'5'::bit(3)", "'10111'::bit(3)"]), ("bit varying(4)", ["'101'", "b'101'", "'x5'", "'101111'::varbit(4)"]),
            ("varchar(3)", ["'abc'", "'abcdef'::varchar(3)", "'ééééé'::varchar(3)"]), ("varchar(3)[]", ["'{abc}'"]), ("character(4)", ["'ab'", "'abcdef'::char(4)"]),
            ("regclass", ["'t'", "'public.t'", "'pg_catalog.pg_class'", "'1259'"]), ("regtype", ["'int4'", "'varchar'"]),
            ("interval", ["interval '1' hour", "'1 day 02:00'", "'90 minutes'", "interval '1-2'"]), ("interval[]", ["'{1 hour}'"]),
            ("time", ["'1:00'"]), ("timetz", ["'1:00+02'"]), ("date", ["'2020-1-1'", "'Jan 1, 2020'"]), ("timestamp", ["'2020-1-1'", "'2020-01-01T10:00'"]), ("timestamptz", ["'2020-1-1 00:00+02'"]),
            ("boolean", ["'t'", "'no'", "true"]), ("bytea", ["'abc'", "'\\xAB'"]), ("uuid", ["'{A0EEBC99-9C0B-4EF8-BB6D-6BB9BD380A11}'"]), ("money", ["'5'", "'1,000.5'"]),
            ("numeric(5,2)", ["'1.505'", "1.5", "'1e2'"]), ("integer", ["'5'", "' 5 '", "-5"]), ("bigint", ["'5'", "5000000000"]), ("real", ["'0.1'", "0.10"]), ("double precision", ["'1e3'", "'NaN'"]),
            ("inet", ["'10.0.0.1/32'"]), ("cidr", ["'10.0.0.0'"]), ("macaddr", ["'08-00-2b-01-02-03'"]), ("int4range", ["'[1,3]'"]), ("point", ["'1,2'"]), ("integer[]", ["'{1, 2}'", "'{01}'", "ARRAY[1, 2]"]), ("text[]", ["'{a, \"b\"}'"]),
            ("tsvector", ["'b a'"]), ("xml", ["'<a/>'"]), ("oid", ["'5'"]), ("pg_lsn", ["'0/00FF'"]), ("text", ["'abc'", "E'a\\tb'"]),
        ];
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync("CREATE TABLE t (a int)", token);

        var wrong = new List<string>();
        foreach (var (type, constants) in types)
        {
            var name = TypeNameNormalizer.Normalize(type);
            foreach (var constant in constants)
            {
                await CheckAsync(constant, name, $"ALTER TABLE t ADD v {type} DEFAULT {constant}", "SELECT pg_get_expr(adbin, adrelid) FROM pg_attrdef");
                if (type is not ("json" or "xml" or "point" or "regclass" or "regtype"))
                {
                    await CheckAsync($"v <> {constant}", name, $"ALTER TABLE t ADD v {type}, ADD CONSTRAINT c CHECK (v <> {constant})", "SELECT pg_get_expr(conbin, conrelid) FROM pg_constraint WHERE conname = 'c'");
                    await CheckAsync($"v IN ({constant}, {constant})", name, $"ALTER TABLE t ADD v {type}, ADD CONSTRAINT c CHECK (v IN ({constant}, {constant}))", "SELECT pg_get_expr(conbin, conrelid) FROM pg_constraint WHERE conname = 'c'");
                }
            }
        }

        wrong.Should().BeEmpty();

        async Task CheckAsync(string written, string type, string statement, string query)
        {
            await database.ExecuteAsync(statement, token);
            var stored = await database.ScalarAsync<string>(query, token);
            await database.ExecuteAsync("ALTER TABLE t DROP v", token);
            var types = new ExpressionTypes(new Dictionary<string, string> { ["v"] = type }, statement.Contains("DEFAULT", StringComparison.Ordinal) ? type : null);
            if (ExpressionNormalizer.Compare(written, stored!) == ComparisonResult.Different || ExpressionNormalizer.Compare(written, stored!, types) == ComparisonResult.Different)
            {
                wrong.Add($"{written} / {stored}");
            }
        }
    }

    /// <summary>A cast that PGDT ignores is one that the server adds: with and without it, the server stores the same.</summary>
    [Theory, PostgresVersionData, IntegrationTest]
    public async Task Only_the_casts_that_the_server_adds_are_ignored(int version)
    {
        var token = TestContext.Current.CancellationToken;
        string[] values = ["n", "m", "d", "v", "c", "e", "1.5", "'1'", "coalesce(n, 0)"];
        string[] operators = ["=", "/", "||"];
        string[] types = ["integer", "numeric", "text", "character varying", "character(3)"];

        // Each group has the same operands, with and without casts. Add values and types to look for more.
        var groups = (from left in values from right in values from symbol in operators select Variants(left).SelectMany(first => Variants(right).Select(second => $"({first} {symbol} {second}) IS NULL")).ToArray()).ToArray();
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync("""
            CREATE TABLE t (n int, s smallint, l bigint, m numeric, d double precision, t text, v varchar, c char(3), z timestamptz, w timestamp, e date);
            CREATE FUNCTION stored(expression text) RETURNS text LANGUAGE plpgsql AS $$
            DECLARE result text;
            BEGIN
              EXECUTE format('ALTER TABLE t ADD CONSTRAINT c CHECK (%s)', expression);
              SELECT pg_get_expr(conbin, conrelid) INTO result FROM pg_constraint WHERE conname = 'c';
              ALTER TABLE t DROP CONSTRAINT c;
              RETURN result;
            EXCEPTION WHEN OTHERS THEN RETURN NULL;
            END $$;
            """, token);
        var known = new ExpressionTypes(new Dictionary<string, string>
        {
            ["n"] = "integer",
            ["s"] = "smallint",
            ["l"] = "bigint",
            ["m"] = "numeric",
            ["d"] = "double precision",
            ["t"] = "text",
            ["v"] = "character varying",
            ["c"] = "character(3)",
            ["z"] = "timestamp with time zone",
            ["w"] = "timestamp without time zone",
            ["e"] = "date",
        });

        var wrong = new List<string>();
        var (same, unsure) = (0, new List<string>());
        foreach (var chunk in groups.Chunk(100))
        {
            var list = string.Join(", ", chunk.SelectMany(group => group).Select(expression => $"('{expression.Replace("'", "''", StringComparison.Ordinal)}')"));
            var stored = JsonSerializer.Deserialize<Dictionary<string, string?>>((await database.ScalarAsync<string>($"SELECT json_object_agg(e, stored(e))::text FROM (SELECT DISTINCT e FROM (VALUES {list}) v (e)) x", token))!)!;
            foreach (var group in chunk)
            {
                var valid = group.Where(expression => stored[expression] is not null).ToArray();
                foreach (var written in valid)
                {
                    foreach (var other in valid.DistinctBy(expression => stored[expression]))
                    {
                        var result = ExpressionNormalizer.Compare(written, stored[other]!, known);
                        var isEqual = result == ComparisonResult.Equal;
                        if (result == ComparisonResult.Different && stored[written] == stored[other])
                        {
                            wrong.Add($"{written} / {stored[other]} are the same");
                        }
                        else if (isEqual && stored[written] != stored[other])
                        {
                            wrong.Add($"{written} / {stored[other]} but {stored[written]}");
                        }
                        else if (stored[written] == stored[other])
                        {
                            same++;
                            if (!isEqual)
                            {
                                unsure.Add($"{written} / {stored[other]}");
                            }
                        }
                    }
                }
            }
        }

        wrong.Should().BeEmpty();

        // Only what the server computes, such as the number in '1'.
        (unsure.Count * 100 / same).Should().BeLessThan(3, "{0}", string.Join('\n', unsure.Take(50)));

        IEnumerable<string> Variants(string value) => types.Select(type => $"({value})::{type}").Prepend(value);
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
                ExpressionNormalizer.Compare(left, left), ExpressionNormalizer.Compare(left, right), ExpressionNormalizer.Compare(left, right, ExpressionTypes.None),
            ],
            maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();

        results.Should().Equal(ComparisonResult.Equal, ComparisonResult.Different, ComparisonResult.Different);

        static string Deep(string last) => string.Concat(Enumerable.Repeat("1 + (", 200)) + last + new string(')', 200);
    }
}
