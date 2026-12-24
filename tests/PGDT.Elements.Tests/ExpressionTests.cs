using PGDT.Catalogs;
using PGDT.Compilation;
using PGDT.Core.Options;
using PGDT.Elements.Constraints;
using PGDT.Text;

namespace PGDT.Elements.Tests;

/// <summary>What PGDT writes in an expression so that it means the same without a search path.</summary>
public class ExpressionTests(PostgresFixture postgres)
{
    private const string Extensions = "CREATE EXTENSION citext; CREATE EXTENSION hstore; CREATE EXTENSION pg_trgm; CREATE EXTENSION ltree; CREATE EXTENSION cube; CREATE EXTENSION earthdistance; CREATE EXTENSION intarray; CREATE EXTENSION isn;";
    private const string Columns = "c citext, d citext, s text, v varchar(9), ch char(3), nm name, n int, m numeric, a citext[], ta text[], ia int[], h hstore, l ltree, q lquery, cu cube, e earth, isbn isbn, b boolean, at timestamptz";

    [Theory, UnitTest]
    [InlineData("c = 'a'", "c OPERATOR(public.=) 'a'")]
    [InlineData("'a' <> c", "'a' OPERATOR(public.<>) c")]
    [InlineData("c IN ('a')", "c OPERATOR(public.=) 'a'")]
    [InlineData("c NOT IN ('a', 'b')", "c OPERATOR(public.<>) ALL(ARRAY['a'::public.citext, 'b'::public.citext])")]
    [InlineData("c NOT LIKE 'a%'", "c OPERATOR(public.!~~) 'a%'")]
    [InlineData("NOT c BETWEEN 'a' AND 'b'", "NOT (c OPERATOR(public.>=) 'a' AND c OPERATOR(public.<=) 'b')")]
    [InlineData("t::citext = 'a'", "t::public.citext OPERATOR(public.=) 'a'")]
    [InlineData("replace(c, 'a', 'b') = t", "public.replace(c, 'a', 'b') = t")]
    [InlineData("replace(t, 'a', 'b') = t", "pg_catalog.replace(t, 'a', 'b') = t")]
    [InlineData("c = t", "c = t")]
    [InlineData("c IN (t, 'a', 'b')", "c OPERATOR(public.=) ANY(ARRAY['a'::public.citext, 'b'::public.citext]) OR c = t")]
    [InlineData("t = 'a'", "t = 'a'")]
    [InlineData("t BETWEEN 'a' AND 'b'", "t BETWEEN 'a' AND 'b'")]
    public void The_operators_of_an_extension_keep_their_schema(string written, string expected)
    {
        var result = ProjectCompilation.Create(ElementKinds.All, new ProjectOptions(), [ReferencedExtension.BuiltIn(18, "citext")!])
            .WithAddedFiles([KeyValuePair.Create("a.sql", SourceText.From($"CREATE EXTENSION citext; CREATE TABLE t (c citext, t text, CONSTRAINT x CHECK ({written}));"))]).GetResult(TestContext.Current.CancellationToken);

        result.Diagnostics.Where(item => item.Severity == Core.Diagnostics.DiagnosticSeverity.Error).Should().BeEmpty();
        result.Model.Find(ConstraintKind.IdOf(new("public", "t"), "x"))!.Get(ConstraintKind.Expression).Should().Be(expected);
    }

    /// <summary>With a schema everywhere, PostgreSQL stores the same as with the search path of the script.</summary>
    [Theory, PostgresVersionData, IntegrationTest]
    public async Task An_expression_means_the_same_without_a_search_path(int version)
    {
        string[] expressions =
        [
            // Two types, of which one is the one of an extension.
            "c = s", "s = c", "c <> s", "c = d", "c = v", "c = ch", "c = nm", "c < 'a'", "c = 'a'::text", "c = 'a'::varchar", "c::text = d", "lower(c) = c", "c = upper(s)", "c || s = d", "c || 'x' = d", "c || d = 'a'", "c = n::text",
            "c = ANY (ARRAY[s])", "c = ANY (ARRAY['a', 'b'])", "c = ANY (ARRAY[d, 'b'])", "c = ANY (a)", "s = ANY (a)", "c = ANY ('{a,b}')", "c <> ALL (ta)", "a = ARRAY['a']::citext[]", "a @> ARRAY[c]", "a[1] = 'a'", "a = '{a}'",
            "c BETWEEN s AND 'b'", "c BETWEEN 'a' AND 'b'", "s BETWEEN c AND d", "c NOT BETWEEN d AND 'x'", "c BETWEEN SYMMETRIC 'a' AND d", "c NOT BETWEEN SYMMETRIC 'a' AND s", "c IN (d)", "c IN (d, 'a')", "c IN (s, 'a')", "c IN (s, 'a', 'b')", "c NOT IN (s, 'a', 'b')", "s IN (c, 'a')", "s IN (c, 'a', 'b')",
            "c IN ('a'::text, 'b')", "c IN ('a'::citext, 'b')", "c IN ('a', NULL)", "s IN ('a'::citext, 'b')", "coalesce(c, 'a') = 'b'", "coalesce(c, s) = 'b'", "coalesce(s, c) = 'b'", "(CASE WHEN b THEN c ELSE d END) = 'a'", "(CASE WHEN b THEN c ELSE s END) = 'a'",
            "(CASE WHEN b THEN 'x' ELSE c END) = 'a'", "greatest(c, d) = 'a'", "nullif(s, 'a') = c", "(c, d) = ('a', 'b')", "(c, d) <> (s, 'b')", "(c, d) < ('a', 'b')", "(c, n) = ('a', 1)", "(c, n) IN (('a', 1), (d, 2))", "CASE s WHEN 'a' THEN c = s ELSE true END",
            "c LIKE 'a%'", "c NOT LIKE s", "c ILIKE 'a%'", "s LIKE c", "c LIKE 'a!%' ESCAPE '!'", "c SIMILAR TO 'a'", "c ~ '^a'", "c !~* s", "s ~ c", "c COLLATE \"C\" = 'a'", "(c = 'a') = b", "NOT c = 'a' AND (d = 'b' OR s = 'c')",
            "strpos(s, c) > 0", "strpos(c, 'a') > 0", "strpos(c, s) > 0", "replace(s, c, 'b') <> 'x'", "replace(c, 'a', 'b') = c", "replace(c, s, 'b') = 'x'", "split_part(c, 'a', 1) = 'b'", "translate(c, 'a', 'b') = 'b'", "regexp_replace(c, 'a', 'b') = 'b'",
            "regexp_match(c, 'a') IS NOT NULL", "length(c) > 1", "length(c::text) > 1", "md5(c) = 'a'", "concat(c, d) = 'a'", "left(c, 1) = 'a'", "substring(c from 1 for 2) = 'a'", "trim(c) = d", "cardinality(a) > 0", "array_position(a, 'x') = 1", "array_position(a, c) = 1",

            "c = current_user", "current_user = c", "c <> session_user", "c = current_schema", "c IN (current_user, 'x')", "c BETWEEN current_user AND 'z'", "c = coalesce(current_user, s)", "c = greatest(s, current_user)", "c = CASE WHEN n > 0 THEN current_user ELSE s END",
            "CASE c WHEN current_user THEN true END", "nullif(c, s) = 'a'", "nullif(c, s) = d", "nullif(s, 'a') = 'b'", "c::text::date < current_date",

            // Operators that only an extension has, or that it has for its types.
            "s % 'abc'", "s <-> 'a' < 1", "similarity(s, 'a') > 0.5", "n % 2 = 0", "v % s", "h - 'a'::text = ''", "h - ARRAY['a'] = h", "h -> 'a' = 'b'", "h ? 'a'", "h ?| ARRAY['a']", "h @> 'a=>1'", "(h || 'a=>1') = h", "h = 'a=>1'", "h -> 'a' IN ('b', 'c')",
            "l <@ 'a.b'", "l ~ 'a.*'", "l ~ q", "l || 'x' = l", "l = 'a'", "l > 'a' AND nlevel(l) > 1", "cu = '(1,2)'", "cu && cube(1)", "cube_dim(cu) = 1", "ia @> ARRAY[1]", "ia && '{1}'", "ia @@ '1&2'", "ia - 1 = '{}'", "ia + 1 = '{}'", "ia = '{1}'", "# ia > 0", "e = e", "e && e", "e <@ cu", "e <-> cu < 1", "hstore(ROW(n, s)) ? 'a'", "hstore(ROW(n, s)) -> 'f1' = '1'","isbn = '978-0-393-04002-9'",
            "n = 1", "n + 1 > m", "m BETWEEN 1 AND n", "at > '2020-01-01'", "-n < 0", "s || n = 'a1'", "ta @> ARRAY[s]", "n IN (1, 2)", "s IN ('a', 'b')", "v = 'a'", "nm = 'a'", "ch IN ('a', 'b')",
        ];
        var token = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync($"{Extensions} CREATE TABLE t ({Columns})", token);
        var names = new[] { "citext", "hstore", "pg_trgm", "ltree", "cube", "earthdistance", "intarray", "isn" };

        var wrong = new List<string>();
        foreach (var expression in expressions)
        {
            var native = await StoreAsync("public", expression);
            var result = ProjectCompilation.Create(ElementKinds.All, new ProjectOptions { PostgresVersion = version }, names.Select(name => ReferencedExtension.BuiltIn(version, name)!))
                .WithAddedFiles([KeyValuePair.Create("a.sql", SourceText.From($"{Extensions} CREATE TABLE t ({Columns}, CONSTRAINT x CHECK ({expression}));"))]).GetResult(token);
            var written = result.Model.Find(ConstraintKind.IdOf(new("public", "t"), "x"))?.Get(ConstraintKind.Expression);
            var errors = result.Diagnostics.Where(item => item.Severity == Core.Diagnostics.DiagnosticSeverity.Error).Select(item => item.Code).ToList();
            var stored = errors.Count > 0 ? string.Join(' ', errors) : await StoreAsync("", written!);
            if (native != stored || !native.StartsWith("CHECK", StringComparison.Ordinal))
            {
                wrong.Add($"{expression}: {native} BUT {written} GIVES {stored}");
            }
        }

        wrong.Should().BeEmpty();

        // What a native database stores, or its refusal.
        async Task<string> StoreAsync(string path, string expression)
        {
            try
            {
                await database.ExecuteAsync($"SET search_path = {(path.Length == 0 ? "''" : path)}; ALTER TABLE public.t DROP CONSTRAINT IF EXISTS x; ALTER TABLE public.t ADD CONSTRAINT x CHECK ({expression})", token);
            }
            catch (Npgsql.PostgresException exception)
            {
                return exception.SqlState + " " + exception.MessageText;
            }

            return (await database.ScalarAsync<string>("SET search_path = ''; SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'x'", token))!;
        }
    }

    [Theory, UnitTest]
    [InlineData("c IS DISTINCT FROM 'a'")]
    [InlineData("nullif(c, 'a') IS NULL")]
    [InlineData("CASE c WHEN 'a' THEN true END")]
    [InlineData("(c, t) < ('a', 'b')")]
    public void A_comparison_without_a_place_for_a_schema_is_refused(string written) =>
        ProjectCompilation.Create(ElementKinds.All, new ProjectOptions(), [ReferencedExtension.BuiltIn(18, "citext")!])
            .WithAddedFiles([KeyValuePair.Create("a.sql", SourceText.From($"CREATE EXTENSION citext; CREATE TABLE t (c citext, t text, CONSTRAINT x CHECK ({written}));"))]).GetResult(TestContext.Current.CancellationToken)
            .Diagnostics.Select(item => item.Code).Should().Equal("PGDT2030");
}
