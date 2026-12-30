using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Options;
using PGDT.Elements.Expressions;
using PGDT.Text;

namespace PGDT.Elements.Tests;

/// <summary>Where a problem inside an expression or a query is in the script.</summary>
[UnitTest]
public class PlaceTests
{
    private const string Before = "CREATE TABLE t (a int, b text, d date);\nCREATE TYPE mood AS ENUM ('good');\n";

    // The place of the problem is between « and ».
    [Theory]

    // Default values and generated columns
    [InlineData("CREATE TABLE x (\n  a int,\n  b int DEFAULT 1 + «missing»(3)\n);", "PGDT2011")]
    [InlineData("CREATE TABLE x (a int DEFAULT «nothing»);", "PGDT2015")]
    [InlineData("CREATE TABLE x (a mood DEFAULT «'bad'»);", "PGDT2034")]
    [InlineData("CREATE TABLE x (a int DEFAULT nextval(«'missing'»));", "PGDT2014")]
    [InlineData("CREATE TABLE x (a int DEFAULT CAST('1' AS «app.missing»));", "PGDT2010")]
    [InlineData("CREATE TABLE x (a int, b int GENERATED ALWAYS AS (a +\r\n    «nothing») STORED);", "PGDT2012")]
    [InlineData("CREATE TABLE x (a date, b text GENERATED ALWAYS AS (upper(«to_char»(a, 'x'))) STORED);", "PGDT2025")]
    [InlineData("CREATE DOMAIN x AS int DEFAULT\n  «missing»(1);", "PGDT2011")]

    // Checks
    [InlineData("CREATE TABLE x (\n  a int,\n  CONSTRAINT c CHECK (a > 0 AND\n    'é' <> «missing»(a))\n);", "PGDT2011")]
    [InlineData("CREATE TABLE x (a int CHECK (a > 0 AND «nothing» > 1));", "PGDT2012")]
    [InlineData("CREATE TABLE x (a int, CHECK (lower('A') = 'a' AND a > «(»SELECT 1)));", "PGDT2024")]
    [InlineData("CREATE TABLE x (a int, CHECK (abs(a) > 0 AND «max»(a) > 1));", "PGDT2031")]
    [InlineData("CREATE TABLE x (b text, CHECK (lower(b) «COLLATE» app.missing = 'a'));", "PGDT2013")]
    [InlineData("CREATE DOMAIN x AS int CONSTRAINT c CHECK (VALUE > 0\n  AND «other» > 1);", "PGDT2033")]

    // Indexes and exclusion constraints
    [InlineData("CREATE INDEX i ON t (\n  a,\n  lower(b),\n  («nothing» + 1));", "PGDT2012")]
    [InlineData("CREATE INDEX i ON t ((«missing»(b)) COLLATE \"C\");", "PGDT2011")]
    [InlineData("CREATE INDEX i ON t (lower(b)) WHERE\n  «missing»(b) > 1;", "PGDT2011")]
    [InlineData("CREATE INDEX i ON t ((lower(b) || (d«::»text)));", "PGDT2025")]
    [InlineData("CREATE INDEX i ON t ((lower(b))) WHERE d > «current_date»;", "PGDT2025")]
    [InlineData("CREATE TABLE x (a int4range, EXCLUDE USING gist (a WITH &&) WHERE («missing»(a)));", "PGDT2011")]

    // Policies and triggers
    [InlineData("ALTER TABLE t ENABLE ROW LEVEL SECURITY; CREATE POLICY p ON t\n  USING (a > 0 AND «nothing» = 1);", "PGDT2036")]
    [InlineData("ALTER TABLE t ENABLE ROW LEVEL SECURITY; CREATE POLICY p ON t USING (a > 0)\n  WITH CHECK (a > «missing»(a));", "PGDT2011")]
    [InlineData("ALTER TABLE t ENABLE ROW LEVEL SECURITY; CREATE POLICY p ON t USING (EXISTS (SELECT FROM\n  «app.missing»));", "PGDT2014")]
    [InlineData("CREATE FUNCTION f() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NEW; END'; CREATE TRIGGER g BEFORE UPDATE ON t FOR EACH ROW\n  WHEN (NEW.a > «missing»(OLD.a)) EXECUTE FUNCTION f();", "PGDT2011")]

    // Statistics
    [InlineData("CREATE STATISTICS s ON a, (lower(b)), (\n  «missing»(b)) FROM t;", "PGDT2011")]

    // Queries whose problem is not about the last name that was read
    [InlineData("CREATE VIEW v AS SELECT a, b FROM t ORDER BY «3»;", "PGDT2042")]
    [InlineData("CREATE VIEW v AS SELECT a FROM t UNION SELECT a FROM t ORDER BY «abs»(1);", "PGDT2042")]
    [InlineData("CREATE VIEW v AS WITH w AS (SELECT a FROM t), «w» AS (SELECT 1) SELECT a FROM t;", "PGDT2037")]
    public void A_problem_has_its_place(string script, string code)
    {
        var (problem, text, expected, start) = Find(script, code);

        text.Substring(problem.Location!.Span.Start, problem.Location.Span.Length).Should().Be(expected);
        problem.Location.Span.Start.Should().Be(start);
        var source = SourceText.From(text);
        problem.Location.Lines.Should().Be(new LinePositionSpan(source.GetLinePosition(problem.Location.Span.Start), source.GetLinePosition(problem.Location.Span.End)));
    }

    // What has no place of its own is at the name of its element, and never at the last name that was read.
    [Theory]
    [InlineData("CREATE VIEW «v» AS SELECT a FROM t UNION SELECT a, b FROM t;", "PGDT2038")]
    [InlineData("CREATE TABLE x (LIKE t); CREATE TABLE o (a int, b int DEFAULT 1 + abs(2)); CREATE TABLE y (a int, «b» int DEFAULT (SELECT 1));", "PGDT2024")]
    public void A_problem_without_a_place_is_at_the_name(string script, string code) => A_problem_has_its_place(script, code);

    [Fact]
    public void A_copy_of_an_index_does_not_have_the_places_of_the_other()
    {
        const string Script = "CREATE TABLE x (b text);\nCREATE INDEX i ON x (missing(b));\nCREATE TABLE y (LIKE x INCLUDING INDEXES);";

        Compile(Script).Diagnostics.Where(diagnostic => diagnostic.Code == "PGDT2011").Select(error => Script.Substring(error.Location!.Span.Start, error.Location.Span.Length)).Should().BeEquivalentTo("missing", "y");
    }

    // Only the text around the expression changes, so the text of the Model stays the same.
    [Theory]
    [InlineData("CREATE TABLE x (a int DEFAULT missing(1));", "\n\nCREATE TABLE x (a int DEFAULT missing(1));")]
    [InlineData("CREATE TABLE x (a int DEFAULT missing(1));", "CREATE TABLE x (a int DEFAULT\n  /* a */ missing(1));")]
    [InlineData("CREATE VIEW x AS SELECT missing(1) AS a;", "CREATE VIEW x AS\n  SELECT  missing(1) AS a;")]
    public void A_place_follows_the_text(string before, string after)
    {
        var project = Project(before);
        project.GetResult(TestContext.Current.CancellationToken);

        var problem = project.WithChangedFile("1.sql", SourceText.From(after)).GetResult(TestContext.Current.CancellationToken).Diagnostics.Should().ContainSingle().Subject;

        problem.Location!.Span.Start.Should().Be(after.IndexOf("missing", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("CREATE TABLE x (a int DEFAULT abs(1), b int GENERATED ALWAYS AS (a + 1) STORED, CHECK (a > 0), EXCLUDE ((a + 1) WITH =) WHERE (a > 1)); CREATE INDEX i ON x ((a + 1)) WHERE a > 0; CREATE TABLE y (LIKE x INCLUDING ALL);")]
    [InlineData("CREATE DOMAIN x AS int DEFAULT abs(1) CHECK (VALUE > 0); CREATE VIEW v AS SELECT a FROM t; CREATE MATERIALIZED VIEW m AS SELECT a FROM t; CREATE STATISTICS s ON (a + 1), b FROM t;")]
    [InlineData("CREATE POLICY p ON t USING (a > 0) WITH CHECK (a > 1); CREATE FUNCTION f() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NEW; END'; CREATE TRIGGER g BEFORE UPDATE ON t FOR EACH ROW WHEN (NEW.a > 0) EXECUTE FUNCTION f();")]
    public void The_model_has_no_places(string script)
    {
        var result = Compile(Before + script);

        result.HasErrors.Should().BeFalse();
        result.Model.Elements.SelectMany(element => element.SelfAndDescendants())
            .Where(element => element.Values.ContainsKey(ScriptPlaces.Property.Name)).Select(element => element.Id.ToString()).Should().BeEmpty();
    }

    private static (Diagnostic Problem, string Text, string Expected, int Start) Find(string script, string code)
    {
        var start = script.IndexOf('«', StringComparison.Ordinal);
        var expected = script[(start + 1)..script.IndexOf('»', StringComparison.Ordinal)];
        var text = Before + script.Replace("«", "", StringComparison.Ordinal).Replace("»", "", StringComparison.Ordinal);
        return (Compile(text).Diagnostics.Should().ContainSingle(diagnostic => diagnostic.Code == code).Subject, text, expected, Before.Length + start);
    }

    private static ProjectCompilation Project(string script) => ProjectCompilation.Create(ElementKinds.All, new ProjectOptions { PostgresVersion = 18 })
        .WithAddedFiles([KeyValuePair.Create("1.sql", SourceText.From(script))]);

    private static CompilationResult Compile(string script) => Project(script).GetResult(TestContext.Current.CancellationToken);
}
