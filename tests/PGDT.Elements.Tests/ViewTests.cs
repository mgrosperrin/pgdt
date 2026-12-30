using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Options;
using PGDT.Text;

namespace PGDT.Elements.Tests;

/// <summary>What PGDT says about views without any server.</summary>
[UnitTest]
public class ViewTests
{
    // The place of the problem is between « and ».
    [Theory]
    [InlineData("CREATE VIEW public.names AS\nSELECT id\nFROM «missing»;", "PGDT2014")]
    [InlineData("CREATE VIEW v AS SELECT a, «missing» FROM t;", "PGDT2036")]
    [InlineData("CREATE VIEW v AS\r\n  -- é\r\n  SELECT  a,\r\n    «other»(b) FROM t;", "PGDT2011")]
    [InlineData("/* before */ CREATE OR REPLACE VIEW v(x) WITH (security_barrier) AS SELECT 'é' || b FROM «app.missing» WHERE a > 1;", "PGDT2014")]
    [InlineData("CREATE\n  VIEW v AS SELECT x.a FROM (SELECT a FROM t WHERE «nothing» IS NULL) x", "PGDT2036")]
    [InlineData("CREATE MATERIALIZED VIEW m AS\nWITH w AS (SELECT * FROM t)\nSELECT w.a FROM w JOIN «missing» ON true\nWITH NO DATA;", "PGDT2014")]
    [InlineData("CREATE VIEW v AS SELECT * FROM t UNION ALL SELECT a, b FROM «missing»;", "PGDT2014")]
    [InlineData("CREATE VIEW v AS SELECT ((«nothing») + 1) AS x FROM t;", "PGDT2036")]
    [InlineData("CREATE VIEW v AS SELECT CAST(«nothing» AS int) AS x FROM t;", "PGDT2036")]
    [InlineData("CREATE VIEW v AS SELECT (t.a), («missing»(1)) FROM t;", "PGDT2011")]
    public void A_problem_in_a_query_has_its_place(string script, string code)
    {
        const string Table = "CREATE TABLE t (a int, b text);\n";
        var start = script.IndexOf('«', StringComparison.Ordinal);
        var expected = script[(start + 1)..script.IndexOf('»', StringComparison.Ordinal)];
        var text = Table + script.Replace("«", "", StringComparison.Ordinal).Replace("»", "", StringComparison.Ordinal);

        var problem = ProjectCompilation.Create(ElementKinds.All, new ProjectOptions { PostgresVersion = 18 })
            .WithAddedFiles([KeyValuePair.Create("1.sql", SourceText.From(text))]).GetResult(TestContext.Current.CancellationToken).Diagnostics.Should().ContainSingle(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Subject;

        problem.Code.Should().Be(code);
        var source = SourceText.From(text);
        text.Substring(problem.Location!.Span.Start, problem.Location.Span.Length).Should().Be(expected);
        problem.Location.Span.Start.Should().Be(Table.Length + start);
        problem.Location.Lines.Should().Be(new LinePositionSpan(source.GetLinePosition(problem.Location.Span.Start), source.GetLinePosition(problem.Location.Span.End)));
    }
}
