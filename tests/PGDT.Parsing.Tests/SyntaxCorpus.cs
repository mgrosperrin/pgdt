using System.Globalization;
using System.Runtime.CompilerServices;
using PGDT.Text;

namespace PGDT.Parsing.Tests;

/// <summary>
/// Statements by family, in the folder of the first PostgreSQL version whose grammar accepts them.
/// </summary>
internal static class SyntaxCorpus
{
    public static IReadOnlyList<CorpusStatement> Statements { get; } = Load();

    private static List<CorpusStatement> Load([CallerFilePath] string sourceFile = "")
    {
        var root = Path.Combine(Path.GetDirectoryName(sourceFile)!, "Corpus");
        var statements = new List<CorpusStatement>();
        foreach (var file in Directory.EnumerateFiles(root, "*.sql", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var since = int.Parse(Path.GetFileName(Path.GetDirectoryName(file))!, CultureInfo.InvariantCulture);
            var text = SourceText.FromBytes(File.ReadAllBytes(file));
            statements.AddRange(PostgresSqlParser.Instance.Split(text)
                .Select(span => new CorpusStatement(since, Path.GetFileName(file), text.GetText(span))));
        }

        return statements;
    }
}

internal sealed record CorpusStatement(int Since, string File, string Sql);
