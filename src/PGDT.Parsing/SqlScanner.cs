using System.Text.RegularExpressions;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Parsing;

/// <summary>
/// Wraps the PostgreSQL scanner, which gives nothing at all when it meets an invalid token, so that the rest of the
/// text is still read.
/// </summary>
internal static partial class SqlScanner
{
    private const int WindowLength = 4096;

    public static TokenList Scan(SourceText source)
    {
        var tokens = new List<SqlToken>();
        var text = source.Text;

        // Almost every text is valid. PostgreSQL's scanner stops at NUL characters, which the slow path handles.
        if (!text.Contains('\0', StringComparison.Ordinal) && Tokenize(text, 0, tokens) is null)
        {
            return new(source, tokens, []);
        }

        return ScanInvalid(source);
    }

    /// <summary>
    /// Reads a window at a time, so that the cost of the scans that fail does not depend on the length of the text.
    /// </summary>
    private static TokenList ScanInvalid(SourceText source)
    {
        var text = source.Text;
        var tokens = new List<SqlToken>();
        var errors = new List<SqlSyntaxError>();
        var position = 0;
        var length = WindowLength;

        while (position < text.Length)
        {
            if (text[position] == '\0')
            {
                var next = text.AsSpan(position).IndexOfAnyExcept('\0');
                position = AddError(position, next < 0 ? text.Length - position : next, SqlSyntaxErrorKind.NulCharacter, "NUL character");
                continue;
            }

            var window = text.Substring(position, Math.Min(length, text.Length - position));
            var nul = window.IndexOf('\0', StringComparison.Ordinal);
            window = nul < 0 ? window : window[..nul];
            var isCut = nul < 0 && position + window.Length < text.Length;
            var known = tokens.Count;

            if (Tokenize(window, position, tokens) is not { } error)
            {
                if (!isCut)
                {
                    position += window.Length;
                }
                else if (tokens.Count > known + 2)
                {
                    // The last tokens may be the start of one that goes on after the window: "$" and "a" of "$a$".
                    position = tokens[^2].Span.Start;
                    tokens.RemoveRange(tokens.Count - 2, 2);
                    length = WindowLength;
                }
                else
                {
                    tokens.RemoveRange(known, tokens.Count - known);
                    length *= 2;
                }

                continue;
            }

            var start = FindInvalidToken(window, error, position, tokens);
            var end = EndOfInvalidToken(window, start, isCut);
            if (isCut && end == window.Length)
            {
                // The error may come from the cut.
                tokens.RemoveRange(known, tokens.Count - known);
                length *= 2;
                continue;
            }

            position = AddError(position + start, end - start, SqlSyntaxErrorKind.Syntax, error.Message ?? "");
            length = WindowLength;
        }

        return new(source, tokens, errors);

        int AddError(int start, int errorLength, SqlSyntaxErrorKind kind, string detail)
        {
            var span = new TextSpan(start, errorLength);
            tokens.Add(new(span, SqlTokenKind.Error, SqlKeywordCategory.None));
            errors.Add(new(kind, detail, span));
            return span.End;
        }
    }

    /// <summary>Adds the tokens of a text to the list, or returns the error and adds nothing.</summary>
    private static Error? Tokenize(string text, int position, List<SqlToken> tokens)
    {
        if (!NativeThreads.Run(() => Parser.Tokenize(text)).TryGetValue(out var scanned, out var error))
        {
            return error;
        }

        foreach (var token in scanned)
        {
            tokens.Add(new(
                TextSpan.FromBounds(position + token.Start, position + token.End),
                Convert(token.Kind),
                Convert(token.KeywordKind)));
        }

        return null;
    }

    /// <summary>Finds where the invalid token starts, and adds the tokens before it.</summary>
    private static int FindInvalidToken(string text, Error error, int position, List<SqlToken> tokens)
    {
        var start = Math.Clamp(error.GetCursorCharOffset(text), 0, text.Length - 1);

        // The error can be in the middle of a token, such as a wrong escape in a string. The text before it then ends
        // with an unterminated token, and the error about that one has its start.
        while (start > 0 && Tokenize(text[..start], position, tokens) is { } earlier)
        {
            start = Math.Clamp(earlier.GetCursorCharOffset(text[..start]), 0, start - 1);
        }

        while (start < text.Length - 1 && char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        return start;
    }

    /// <summary>
    /// A string, a quoted name or a comment runs to its end, or to the end of the text. Any other invalid token stops
    /// at the next space or separator.
    /// </summary>
    private static int EndOfInvalidToken(string text, int start, bool isCut)
    {
        var quote = start;
        while (quote < text.Length && (char.IsAsciiLetter(text[quote]) || text[quote] == '&') && quote < start + 2)
        {
            quote++;
        }

        if (quote < text.Length && text[quote] is '\'' or '"')
        {
            var hasEscapes = text[start] is 'e' or 'E';
            for (var index = quote + 1; index < text.Length; index++)
            {
                if (hasEscapes && text[index] == '\\')
                {
                    index++;
                }
                else if (text[index] == text[quote])
                {
                    if (index + 1 < text.Length && text[index + 1] == text[quote])
                    {
                        index++;
                    }
                    else if (NextPart(text, index + 1) is { } next && (isCut || next < text.Length))
                    {
                        index = next;
                    }
                    else
                    {
                        return index + 1;
                    }
                }
            }

            return text.Length;
        }

        if (text.AsSpan(start).StartsWith("/*") || DollarQuote().IsMatch(text, start))
        {
            return text.Length;
        }

        var end = start + 1;
        while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not (';' or ',' or ')' or '('))
        {
            end++;
        }

        return end;
    }

    /// <summary>
    /// The quote that continues a string after its closing quote: a string goes on when only spaces and comments, with
    /// at least one new line, are between two parts. The length of the text when it ends before this is known.
    /// </summary>
    private static int? NextPart(string text, int index)
    {
        var hasNewLine = false;
        while (index < text.Length)
        {
            if (char.IsWhiteSpace(text[index]))
            {
                hasNewLine |= text[index] is '\n' or '\r';
                index++;
            }
            else if (text.AsSpan(index).StartsWith("--"))
            {
                var length = text.AsSpan(index).IndexOfAny('\n', '\r');
                index = length < 0 ? text.Length : index + length;
            }
            else
            {
                return hasNewLine && text[index] == '\'' ? index : null;
            }
        }

        return index;
    }

    [GeneratedRegex("""\G\$([A-Za-z_\u0080-\uFFFF][A-Za-z_0-9\u0080-\uFFFF]*)?\$""", RegexOptions.CultureInvariant)]
    private static partial Regex DollarQuote();

    private static SqlTokenKind Convert(PgSqlParser.SqlTokenKind kind) => kind switch
    {
        PgSqlParser.SqlTokenKind.Keyword => SqlTokenKind.Keyword,
        PgSqlParser.SqlTokenKind.Identifier => SqlTokenKind.Identifier,
        PgSqlParser.SqlTokenKind.StringLiteral => SqlTokenKind.StringLiteral,
        PgSqlParser.SqlTokenKind.NumericLiteral => SqlTokenKind.NumericLiteral,
        PgSqlParser.SqlTokenKind.Parameter => SqlTokenKind.Parameter,
        PgSqlParser.SqlTokenKind.Operator => SqlTokenKind.Operator,
        PgSqlParser.SqlTokenKind.Comment => SqlTokenKind.Comment,
        _ => SqlTokenKind.Punctuation,
    };

    private static SqlKeywordCategory Convert(KeywordKind kind) => kind switch
    {
        KeywordKind.UnreservedKeyword => SqlKeywordCategory.Unreserved,
        KeywordKind.ColNameKeyword => SqlKeywordCategory.ColumnName,
        KeywordKind.TypeFuncNameKeyword => SqlKeywordCategory.TypeOrFunctionName,
        KeywordKind.ReservedKeyword => SqlKeywordCategory.Reserved,
        _ => SqlKeywordCategory.None,
    };
}
