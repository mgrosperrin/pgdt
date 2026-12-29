using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Options;
using PGDT.Text;

namespace PGDT.Elements.Tests;

/// <summary>
/// Functions in PL/pgSQL as people write them. <see cref="PlpgsqlOracleTests"/> runs each one: what works has no warning, and
/// what fails has one, or is in the list of what PGDT does not see.
/// </summary>
[UnitTest]
public class PlpgsqlTests
{
    internal const string Missed = "missed";

    private static readonly string Schema = Read("schema.sql");

    public static IEnumerable<TheoryDataRow<int, string, string?>> All() => [
        .. Parts("valid.sql").Select((part, index) => new TheoryDataRow<int, string, string?>(index, "valid", null)),
        .. Parts("broken.sql").Select((part, index) => new TheoryDataRow<int, string, string?>(index, "broken", part.Header.Split(' ')[0])),
    ];

    [Theory]
    [MemberData(nameof(All))]
    public void A_body_has_the_warnings_that_a_call_would_give(int index, string file, string? code)
    {
        var script = Parts(file + ".sql")[index].Script;
        var text = Schema + script.Replace("«", "", StringComparison.Ordinal).Replace("»", "", StringComparison.Ordinal);

        var problems = Compile(text, new()).ToList();

        problems.Should().AllSatisfy(problem => problem.Severity.Should().Be(DiagnosticSeverity.Warning, problem.ToString()));
        problems.Select(problem => problem.Code).Should().Equal(code is null or Missed ? [] : [code], string.Join("\n", problems));
        if (script.IndexOf('«', StringComparison.Ordinal) is >= 0 and var start)
        {
            text.Substring(problems[0].Location!.Span.Start, problems[0].Location!.Span.Length).Should().Be(script[(start + 1)..script.IndexOf('»', StringComparison.Ordinal)]);
            problems[0].Location!.Span.Start.Should().Be(Schema.Length + start);
        }

        Compile(text, new() { CheckPlpgsqlBodies = false }).Should().BeEmpty();
    }

    [Fact]
    public void The_corpus_is_large_enough() => (Parts("valid.sql").Count + Parts("broken.sql").Count).Should().BeGreaterThan(60);

    internal static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Plpgsql", name)).ReplaceLineEndings("\n");

    internal static List<(string Header, string Script)> Parts(string file) =>
        [.. Read(file).Split("--- ", StringSplitOptions.RemoveEmptyEntries).Select(part => (part[..part.IndexOf('\n', StringComparison.Ordinal)], part[(part.IndexOf('\n', StringComparison.Ordinal) + 1)..]))];

    private static IEnumerable<Diagnostic> Compile(string script, ProjectOptions options) => ProjectCompilation.Create(ElementKinds.All, options)
        .WithAddedFiles([KeyValuePair.Create("1.sql", SourceText.From(script))]).GetResult(TestContext.Current.CancellationToken)
        .Diagnostics.Where(diagnostic => diagnostic.Severity != DiagnosticSeverity.Info && diagnostic.Code != "PGDT1033");
}
