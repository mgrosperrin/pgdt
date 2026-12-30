namespace PGDT.VisualStudio.Editor;

/// <summary>What the comment commands change in lines. An insertion and a removal are at a column of a line.</summary>
internal static class LineComments
{
    private const string Mark = "--";

    /// <summary>Puts the marks in one column, as the other editors do. Empty lines stay empty.</summary>
    public static List<(int Line, int Column, int Remove, string Insert)> Comment(IReadOnlyList<string> lines)
    {
        var written = Written(lines);
        var column = written.Count == 0 ? 0 : written.Min(line => Indentation(lines[line]));
        return [.. written.Select(line => (line, column, 0, Mark + " "))];
    }

    /// <summary>Takes away one mark, and the space that <see cref="Comment"/> writes after it.</summary>
    public static List<(int Line, int Column, int Remove, string Insert)> Uncomment(IReadOnlyList<string> lines) =>
        [.. Written(lines).Where(line => IsComment(lines[line])).Select(line =>
        {
            var column = Indentation(lines[line]);
            var end = column + Mark.Length;
            return (line, column, end < lines[line].Length && lines[line][end] == ' ' ? Mark.Length + 1 : Mark.Length, "");
        })];

    /// <summary>Takes the marks away when all the lines have one.</summary>
    public static List<(int Line, int Column, int Remove, string Insert)> Toggle(IReadOnlyList<string> lines) =>
        Written(lines).All(line => IsComment(lines[line])) ? Uncomment(lines) : Comment(lines);

    private static List<int> Written(IReadOnlyList<string> lines) => [.. Enumerable.Range(0, lines.Count).Where(line => lines[line].Trim().Length > 0)];

    private static int Indentation(string line) => line.Length - line.TrimStart().Length;

    private static bool IsComment(string line) => line.TrimStart().StartsWith(Mark, StringComparison.Ordinal);
}
