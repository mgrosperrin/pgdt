using PGDT.Text;
using PgSqlParser;

namespace PGDT.Parsing;

/// <summary>
/// Wraps the PostgreSQL scanner, which gives nothing at all when it meets an invalid token, so that the rest of the
/// text is still read.
/// </summary>
internal static class SqlScanner
{
    // Every invalid token costs another pass. Past this number the text is not SQL, and reading on helps no one.
    private const int MaximumErrors = 50;

    public static TokenList Scan(SourceText source)
    {
        var tokens = new List<SqlToken>();
        var errors = new List<SqlSyntaxError>();
        var text = source.Text;
        var position = 0;

        while (position < text.Length)
        {
            var rest = text[position..];
            var nul = rest.IndexOf('\0', StringComparison.Ordinal);
            var readable = nul < 0 ? rest : rest[..nul];

            if (TryScan(readable, position, tokens) is not { } error)
            {
                position += readable.Length;
                if (nul >= 0)
                {
                    AddError(new(position, 1), SqlSyntaxErrorKind.NulCharacter, "NUL character");
                    position++;
                }

                continue;
            }

            var start = Math.Clamp(error.GetCursorCharOffset(readable), 0, readable.Length - 1);
            if (start > 0 && TryScan(readable[..start], position, tokens) is not null)
            {
                // The text before the error does not scan on its own: give up on finding tokens in it.
                start = 0;
            }

            var length = errors.Count >= MaximumErrors ? readable.Length - start : ErrorLength(readable, start, error);
            AddError(new(position + start, length), SqlSyntaxErrorKind.Syntax, error.Message ?? "");
            position += start + length;
        }

        return new(source, tokens, errors);

        void AddError(TextSpan span, SqlSyntaxErrorKind kind, string detail)
        {
            tokens.Add(new(span, SqlTokenKind.Error, SqlKeywordCategory.None));
            errors.Add(new(kind, detail, span));
        }
    }

    /// <summary>Adds the tokens of a text to the list, or returns the error and adds nothing.</summary>
    private static Error? TryScan(string text, int position, List<SqlToken> tokens)
    {
        if (!Parser.Tokenize(text).TryGetValue(out var scanned, out var error))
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

    /// <summary>
    /// An unterminated string, name or comment runs to the end of the text. Any other invalid token stops at the
    /// next space or separator.
    /// </summary>
    private static int ErrorLength(string text, int start, Error error)
    {
        if (error.Message?.StartsWith("unterminated", StringComparison.Ordinal) == true)
        {
            return text.Length - start;
        }

        var end = start + 1;
        while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not (';' or ',' or ')' or '('))
        {
            end++;
        }

        return end - start;
    }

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
