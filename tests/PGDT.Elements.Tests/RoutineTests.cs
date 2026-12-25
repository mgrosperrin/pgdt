using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Options;
using PGDT.Text;

namespace PGDT.Elements.Tests;

/// <summary>What PGDT says about functions without any server.</summary>
[UnitTest]
public class RoutineTests
{
    // The place of the problem is between « and ».
    [Theory]
    [InlineData("CREATE FUNCTION f() RETURNS int LANGUAGE sql AS 'SELECT «missing» FROM t'", "PGDT2036")]
    [InlineData("CREATE FUNCTION f() RETURNS text LANGUAGE sql AS 'SELECT ''it''''s'' || b || «other»(1) FROM t'", "PGDT2011")]
    [InlineData("CREATE FUNCTION f() RETURNS text LANGUAGE sql AS '\n SELECT ''a'';\n SELECT ''b'' || «other»(1)'", "PGDT2011")]
    [InlineData("CREATE FUNCTION f() RETURNS int LANGUAGE sql AS $body$\r\n    SELECT 1;\r\n    -- é\r\n    SELECT a FROM «nothing»;\r\n$body$", "PGDT2014")]
    [InlineData("CREATE FUNCTION f() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT 1; SELECT missing FROM t; END", "PGDT2036")]
    [InlineData("CREATE FUNCTION f() RETURNS void LANGUAGE sql AS 'INSERT INTO t (a, «z») VALUES (1, 2)'", "PGDT2012")]
    [InlineData("CREATE FUNCTION f() RETURNS int LANGUAGE sql AS 'SELECT FRM «1» 2'", "PGDT1054")]
    [InlineData("CREATE FUNCTION f(a int) RETURNS int LANGUAGE sql «STABLE» IMMUTABLE AS 'SELECT 1'", null)]
    public void A_problem_in_a_body_has_its_place(string script, string? code)
    {
        const string Table = "CREATE TABLE t (a int, b text);\n";
        var expected = script.IndexOf('«', StringComparison.Ordinal) is >= 0 and var start && code is not null
            ? script[(start + 1)..script.IndexOf('»', StringComparison.Ordinal)] : null;
        var text = Table + script.Replace("«", "", StringComparison.Ordinal).Replace("»", "", StringComparison.Ordinal);

        var problem = Errors(text).Should().ContainSingle().Subject;

        if (code is not null)
        {
            problem.Code.Should().Be(code);
        }

        if (expected is not null)
        {
            text.Substring(problem.Location!.Span.Start, problem.Location.Span.Length).Should().Be(expected);
            problem.Location.Lines.Should().Be(new LinePositionSpan(SourceText.From(text).GetLinePosition(problem.Location.Span.Start), SourceText.From(text).GetLinePosition(problem.Location.Span.End)));
            problem.Location.Span.Start.Should().Be(Table.Length + script.IndexOf('«', StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("CREATE FUNCTION f() RETURNS int LANGUAGE sql SET search_path = \"$user\", public AS 'SELECT a FROM missing'")]
    [InlineData("CREATE FUNCTION f() RETURNS int LANGUAGE plpgsql AS 'BEGIN RETURN (SELECT a FROM missing); END'")]
    [InlineData("CREATE FUNCTION f() RETURNS int LANGUAGE sql AS 'CREATE TEMP TABLE x (a int); SELECT 1'")]
    public void What_only_a_call_can_tell_is_not_an_error(string script) => Errors(script).Should().BeEmpty();

    [Theory]
    [InlineData("CREATE PROCEDURE p(a int DEFAULT 1, b int) LANGUAGE sql AS ''", "The argument 2 of public.p(integer, integer) must have a default value, because an argument before it has one.")]
    [InlineData("CREATE FUNCTION f() RETURNS int LANGUAGE sql COST 0 AS 'SELECT 1'", "public.f() cannot have the value 0 after COST.")]
    [InlineData("CREATE FUNCTION f() RETURNS int LANGUAGE sql PARALLEL never AS 'SELECT 1'", "public.f() cannot have the value never after PARALLEL.")]
    [InlineData("CREATE TABLE t (a int); CREATE FUNCTION f() RETURNS void LANGUAGE sql AS 'INSERT INTO t (a) VALUES (1, 2)'", "The statement gives 2 values for the 1 columns of public.t.")]
    [InlineData("CREATE FUNCTION f() RETURNS int LANGUAGE sql AS 'SELECT $2'", "The number $2 is not the one of an argument: the function has 0.")]
    [InlineData("CREATE FUNCTION f(OUT a int) RETURNS text LANGUAGE sql AS 'SELECT 1'", "The arguments of public.f() give the result integer, but its RETURNS clause says text.")]
    [InlineData("CREATE PROCEDURE p() LANGUAGE sql AS 'CALL q(1)'", "No function q accepts this number of arguments: 1.")]
    public void A_message_says_each_thing_in_its_place(string script, string expected) =>
        Errors(script).Select(error => ProductAssemblies.Render(error.Message)).Should().Equal(expected);

    private static IEnumerable<Diagnostic> Errors(string script) => ProjectCompilation.Create(ElementKinds.All, new ProjectOptions { PostgresVersion = 18 })
        .WithAddedFiles([KeyValuePair.Create("1.sql", SourceText.From(script))]).GetResult(TestContext.Current.CancellationToken)
        .Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
}
