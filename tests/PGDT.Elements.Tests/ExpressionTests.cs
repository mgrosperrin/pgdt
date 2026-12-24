using PGDT.Catalogs;
using PGDT.Compilation;
using PGDT.Core.Options;
using PGDT.Elements.Constraints;
using PGDT.Text;

namespace PGDT.Elements.Tests;

/// <summary>What PGDT writes in an expression so that it means the same without a search path.</summary>
[UnitTest]
public class ExpressionTests
{
    [Theory]
    [InlineData("c = 'a'", "c OPERATOR(public.=) 'a'")]
    [InlineData("'a' <> c", "'a' OPERATOR(public.<>) c")]
    [InlineData("c IN ('a')", "c OPERATOR(public.=) 'a'")]
    [InlineData("c NOT IN ('a', 'b')", "c OPERATOR(public.<>) ALL(ARRAY['a'::public.citext, 'b'::public.citext])")]
    [InlineData("c NOT LIKE 'a%'", "c OPERATOR(public.!~~) 'a%'")]
    [InlineData("NOT c BETWEEN 'a' AND 'b'", "NOT (c OPERATOR(public.>=) 'a' AND c OPERATOR(public.<=) 'b')")]
    [InlineData("t::citext = 'a'", "t::public.citext OPERATOR(public.=) 'a'")]
    [InlineData("replace(c, 'a', 'b') = t", "public.replace(c, 'a', 'b') = t")]
    [InlineData("replace(t, 'a', 'b') = t", "pg_catalog.replace(t, 'a', 'b') = t")]
    [InlineData("t = 'a'", "t = 'a'")]
    [InlineData("t BETWEEN 'a' AND 'b'", "t BETWEEN 'a' AND 'b'")]
    public void The_operators_of_an_extension_keep_their_schema(string written, string expected)
    {
        var result = ProjectCompilation.Create(ElementKinds.All, new ProjectOptions(), [ReferencedExtension.BuiltIn(18, "citext")!])
            .WithAddedFiles([KeyValuePair.Create("a.sql", SourceText.From($"CREATE EXTENSION citext; CREATE TABLE t (c citext, t text, CONSTRAINT x CHECK ({written}));"))]).GetResult(TestContext.Current.CancellationToken);

        result.Diagnostics.Where(item => item.Severity == Core.Diagnostics.DiagnosticSeverity.Error).Should().BeEmpty();
        result.Model.Find(ConstraintKind.IdOf(new("public", "t"), "x"))!.Get(ConstraintKind.Expression).Should().Be(expected);
    }
}
