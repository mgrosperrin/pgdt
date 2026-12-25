using System.Globalization;
using PGDT.Compilation;
using PGDT.Core.Modeling;
using PGDT.Text;

namespace PGDT.Elements.Tests;

/// <summary>With the real kinds, a changed project gives what a new one would: elements take parts of others.</summary>
[UnitTest]
public class IncrementalTests
{
    private static readonly string[] Texts =
    [
        "CREATE TABLE t (id int NOT NULL, name text DEFAULT 'x', CHECK (id > 0)); COMMENT ON COLUMN t.id IS 'of t'",
        "-- moved\nCREATE TABLE t (id int NOT NULL, name text DEFAULT 'x', CHECK (id > 0)); COMMENT ON COLUMN t.id IS 'of t'",
        "CREATE TABLE t (id bigserial PRIMARY KEY, other date)",
        "CREATE TABLE app.t (id text, hidden int)",
        "CREATE TABLE copy (LIKE t INCLUDING ALL, more int); COMMENT ON COLUMN copy.more IS 'm'",
        "CREATE TABLE copy (LIKE v)",
        "CREATE TABLE second (LIKE copy INCLUDING COMMENTS)",
        "CREATE TABLE child (extra int) INHERITS (t)",
        "CREATE VIEW v AS SELECT * FROM t",
        "CREATE VIEW v AS SELECT f(id) AS f, t.* FROM t; COMMENT ON COLUMN v.f IS 'of v'",
        "CREATE VIEW w AS SELECT v.*, 1 AS one FROM v JOIN copy ON true",
        "CREATE VIEW w AS SELECT (r()).*",
        "CREATE MATERIALIZED VIEW m AS SELECT * FROM w; CREATE INDEX ON m (one)",
        "CREATE VIEW t AS SELECT * FROM w",
        "CREATE FUNCTION f(int) RETURNS text LANGUAGE sql AS 'SELECT 1::text'",
        "CREATE FUNCTION f(bigint) RETURNS date LANGUAGE sql AS 'SELECT now()::date'",
        "CREATE FUNCTION r() RETURNS SETOF v LANGUAGE sql AS 'SELECT * FROM v'",
        "CREATE TYPE pair AS (a int, b text); CREATE FUNCTION r() RETURNS pair LANGUAGE sql AS 'SELECT 1, 2'",
        "CREATE TABLE copy (LIKE pair)",
        "CREATE TABEL t",
        "",
    ];

    [Fact]
    public void A_copy_of_a_table_without_any_constraint_has_its_comments()
    {
        var compilation = ProjectCompilation.Create(ElementKinds.All, new()).WithAddedFile("a.sql", SourceText.From("""
            CREATE TABLE t (id int); COMMENT ON COLUMN t.id IS 'of t'; CREATE TABLE copy (LIKE t INCLUDING COMMENTS);
            """));

        compilation.GetResult(TestContext.Current.CancellationToken).Model.Find(ElementId.Parse("column:public.copy.id"))!.Comment.Should().Be("of t");
    }

    [Fact]
    public void An_incremental_result_is_the_one_of_a_new_project()
    {
        var token = TestContext.Current.CancellationToken;
        var empty = ProjectCompilation.Create(ElementKinds.All, new() { SearchPath = ["public", "app"] });
        Parallel.For(0, 40, seed =>
        {
            var random = new Random(seed);
            var compilation = empty;
            for (var step = 0; step < 40; step++)
            {
                var path = string.Create(CultureInfo.InvariantCulture, $"{random.Next(9)}.sql");
                var text = SourceText.From(Texts[random.Next(Texts.Length)]);
                compilation = !compilation.Paths.Contains(path) ? compilation.WithAddedFile(path, text)
                    : random.Next(5) == 0 ? compilation.WithRemovedFile(path)
                    : compilation.WithChangedFile(path, text);
                var actual = compilation.GetResult(token);
                var expected = empty.WithAddedFiles(compilation.Paths.Select(name => KeyValuePair.Create(name, compilation.GetText(name)!))).GetResult(token);

                actual.Diagnostics.Should().Equal(expected.Diagnostics);
                Describe(actual).Should().Be(Describe(expected));
            }
        });

        // Places are not part of the equality of a Model.
        static string Describe(CompilationResult result) => string.Join('\n',
            result.Model.Elements.SelectMany(element => element.SelfAndDescendants()).Select(element => $"{element.Id} {element.Origin}")
                .Concat(result.Model.Dependencies.Dependencies.Select(dependency => $"{dependency} {dependency.Location}"))
                .Append(System.Text.Encoding.UTF8.GetString(ModelJson.Serialize(result.Model))));
    }
}
