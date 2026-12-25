using PGDT.Text;

namespace PGDT.Parsing;

/// <summary>Where the body of a routine is in its script.</summary>
public sealed class RoutineText
{
    private readonly SourceText _source;
    private readonly TextSpan _span;
    private readonly string _content;

    /// <param name="statement">The routine.</param>
    /// <param name="optionLocation">The location of the <c>AS</c> option.</param>
    /// <param name="content">The body as the server reads it: a quoted one has lost its escapes.</param>
    internal RoutineText(ParsedStatement statement, int optionLocation, string content)
    {
        _source = statement.Script.Source;
        _span = Find(statement, optionLocation);
        _content = content;
    }

    /// <summary>The body of a statement that creates a function, or <see langword="null"/> when it has no text between quotes.</summary>
    public static RoutineText? Find(ParsedStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        return statement.Statement is PgSqlParser.CreateFunctionStmt routine
            && routine.Options.Select(node => node.DefElem).FirstOrDefault(option => option.Defname == "as") is { Arg.List.Items: [{ String.Sval: { } content }, ..] } option
            ? new(statement, option.Location, content) { Language = routine.Options.Select(node => node.DefElem).FirstOrDefault(other => other.Defname == "language")?.Arg.String?.Sval } : null;
    }

    /// <summary>The language, or <see langword="null"/> when the statement does not say it.</summary>
    public string? Language { get; private init; }

    /// <summary>The characters between the quotes.</summary>
    public TextSpan Span => _span;

    /// <summary>Whether the script has the same characters: nothing is escaped.</summary>
    public bool IsVerbatim => _source.Text.AsSpan(_span.Start, _span.Length).SequenceEqual(_content);

    /// <summary>The body as the server reads it.</summary>
    public string Content => _content;

    /// <summary>
    /// Whether <see cref="ToScript"/> gives the exact place, so that the script can be changed there. If not, it is an
    /// <c>E''</c> string with backslashes, or a string in several parts.
    /// </summary>
    public bool IsExact => IsVerbatim || HasOnlyQuotes;

    private bool HasOnlyQuotes => _source.GetText(_span).Replace("''", "'", StringComparison.Ordinal) == _content;

    /// <summary>What to write in the script for a part of the content.</summary>
    /// <param name="content">The part.</param>
    public string Escape(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return _source.Text[_span.Start - 1] == '$' ? content : content.Replace("'", "''", StringComparison.Ordinal);
    }

    /// <summary>Converts a span of the content.</summary>
    public TextSpan ToScript(TextSpan span)
    {
        if (IsVerbatim)
        {
            return new(_span.Start + span.Start, span.Length);
        }

        if (HasOnlyQuotes)
        {
            return TextSpan.FromBounds(Unescape(span.Start), Unescape(span.End));
        }

        // An E'' string with backslashes, or a string in several parts.
        return GetLineSpan(1 + _content.AsSpan(0, span.Start).Count('\n'));

        // Every quote of the content is two characters in the script.
        int Unescape(int offset) => _span.Start + offset + _content.AsSpan(0, offset).Count('\'');
    }

    /// <summary>A line of the body, counting from 1, without the spaces around it.</summary>
    /// <remarks>The whole body when the script does not have the same lines, such as <c>E'BEGIN\nEND'</c>.</remarks>
    public TextSpan GetLineSpan(int lineNumber)
    {
        if (_source.Text.AsSpan(_span.Start, _span.Length).Count('\n') != _content.AsSpan().Count('\n'))
        {
            return _span;
        }

        var line = _source.GetLinePosition(_span.Start).Line + Math.Max(1, lineNumber) - 1;
        var last = _source.GetLinePosition(_span.End).Line;
        var span = _source.GetLineSpan(Math.Min(line, last));

        // Only the part of the line that belongs to the body.
        var start = Math.Max(span.Start, _span.Start);
        var end = Math.Min(span.End, _span.End);
        while (start < end && char.IsWhiteSpace(_source.Text[start]))
        {
            start++;
        }

        while (end > start && char.IsWhiteSpace(_source.Text[end - 1]))
        {
            end--;
        }

        return TextSpan.FromBounds(start, Math.Max(start, end));
    }

    /// <summary>The characters of the body, without the quotes around it.</summary>
    private static TextSpan Find(ParsedStatement statement, int optionLocation)
    {
        var tokens = statement.Script.Tokens;
        var index = statement.GetTokenSpan(optionLocation) is { } keyword ? tokens.IndexAt(keyword.Start) : tokens.Count;
        while (index < tokens.Count && tokens[index].Kind != SqlTokenKind.StringLiteral)
        {
            index++;
        }

        if (index == tokens.Count)
        {
            return statement.Span;
        }

        var span = tokens[index].Span;
        var literal = tokens.TextOf(index);
        if (literal[0] == '$')
        {
            var delimiter = literal[1..].IndexOf('$') + 2;
            return TextSpan.FromBounds(span.Start + delimiter, span.End - delimiter);
        }

        var quote = literal.IndexOf('\'') + 1;
        return TextSpan.FromBounds(span.Start + quote, span.End - 1);
    }
}
