using System.Globalization;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.Elements.Routines;

/// <summary>
/// Where the text of a body starts, counted from the name of the function: it stays the same when something is added to the
/// file before the function.
/// </summary>
/// <param name="Lines">How many lines after the name.</param>
/// <param name="Column">The place in its line.</param>
/// <param name="Offset">How many characters after the start of the name.</param>
/// <param name="HasCarriageReturns">Whether each line ends with two characters in the script.</param>
/// <param name="HasTwoQuotes">Whether each quote is two characters in the script.</param>
internal sealed record BodyPosition(int Lines, int Column, int Offset, bool HasCarriageReturns, bool HasTwoQuotes)
{
    /// <summary>The position in a script, or <see langword="null"/> when backslashes hide some characters.</summary>
    public static BodyPosition? Of(ParsedStatement statement, TextSpan name)
    {
        if (RoutineText.Find(statement) is not { IsExact: true } text)
        {
            return null;
        }

        var source = statement.Script.Source;
        var (from, to) = (source.GetLinePosition(name.Start), source.GetLinePosition(text.Span.Start));
        return new(to.Line - from.Line, to.Character, text.Span.Start - name.Start, source.GetText(text.Span).Contains("\r\n", StringComparison.Ordinal), !text.IsVerbatim);
    }

    /// <summary>Reads what <see cref="ToString"/> made.</summary>
    public static BodyPosition? Parse(string? text) => text?.Split(':') is [var lines, var column, var offset, var ending, var quotes]
        ? new(Number(lines), Number(column), Number(offset), ending == "crlf", quotes == "2") : null;

    /// <summary>The place in the script of a part of the text.</summary>
    /// <param name="body">The text, with the line endings of PostgreSQL.</param>
    /// <param name="span">The part.</param>
    /// <param name="name">Where the name of the function is.</param>
    public SourceLocation Locate(SourceText body, TextSpan span, SourceLocation name)
    {
        var (start, end) = (ToScript(span.Start), ToScript(span.End));
        return new(name.Path, TextSpan.FromBounds(start.Offset, end.Offset), new(start.Position, end.Position));

        (int Offset, LinePosition Position) ToScript(int offset)
        {
            var position = body.GetLinePosition(offset);
            var line = offset - position.Character;
            return (name.Span.Start + Offset + offset + (HasCarriageReturns ? position.Line : 0) + QuotesIn(0, offset),
                new(name.Lines.Start.Line + Lines + position.Line, position.Character + QuotesIn(line, offset) + (position.Line == 0 ? Column : 0)));
        }

        int QuotesIn(int from, int to) => HasTwoQuotes ? body.Text.AsSpan(from, to - from).Count('\'') : 0;
    }

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Lines}:{Column}:{Offset}:{(HasCarriageReturns ? "crlf" : "lf")}:{(HasTwoQuotes ? 2 : 1)}");

    private static int Number(string text) => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
}
