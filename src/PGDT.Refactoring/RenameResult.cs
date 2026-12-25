using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Text;

namespace PGDT.Refactoring;

/// <summary>A piece of a file to replace.</summary>
/// <param name="Path">The file, as the compilation names it.</param>
/// <param name="Span">What goes. Empty to only add something.</param>
/// <param name="NewText">What takes its place.</param>
public sealed record TextEdit(string Path, TextSpan Span, string NewText);

/// <summary>What a rename does to a project.</summary>
/// <param name="Edits">What to change in the definition scripts, sorted. Nothing overlaps.</param>
/// <param name="Renames">
/// What to record in the Refactorlog, in order: what was asked, then the names that PostgreSQL would generate from the
/// new name and that a database still has from the old one.
/// </param>
/// <param name="Diagnostics">Why it is not possible, or what a person has to look at.</param>
public sealed record RenameResult(
    ImmutableArray<TextEdit> Edits, ImmutableArray<(ElementId From, ElementId To)> Renames, ImmutableArray<Diagnostic> Diagnostics)
{
    /// <summary>Whether nothing must be done.</summary>
    public bool HasErrors => Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

    /// <summary>A text with the edits of its file.</summary>
    public string Apply(string path, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Apply(text, Edits.Where(edit => edit.Path == path));
    }

    internal static string Apply(string text, IEnumerable<TextEdit> edits)
    {
        var result = new System.Text.StringBuilder(text);
        foreach (var edit in edits.OrderByDescending(edit => edit.Span))
        {
            result.Remove(edit.Span.Start, edit.Span.Length).Insert(edit.Span.Start, edit.NewText);
        }

        return result.ToString();
    }
}
