using System.Text;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.Import;

/// <summary>
/// Makes generated SQL look like what people write. It only changes the quotes around names and the space between words:
/// the meaning stays, and what is between simple quotes or dollars is not touched.
/// </summary>
internal static class ReadableSql
{
    private static readonly string[] Clauses = ["FROM", "WHERE", "HAVING", "LIMIT", "OFFSET", "UNION", "EXCEPT", "INTERSECT", "WINDOW", "FETCH"];
    private static readonly string[] BeforeJoin = ["LEFT", "RIGHT", "FULL", "INNER", "CROSS", "NATURAL"];

    /// <summary>Writes a statement again.</summary>
    /// <param name="sql">The statement, without its semicolon.</param>
    /// <param name="hasQuery">Whether it has a query on one line, as the server gives it.</param>
    public static string Write(string sql, bool hasQuery)
    {
        var tokens = PostgresSqlParser.Instance.Scan(SourceText.From(sql));
        var result = new StringBuilder(sql.Length);
        var (last, depth, isList) = (0, 0, false);
        for (var index = 0; index < tokens.Count; index++)
        {
            var span = tokens[index].Span;
            depth -= tokens.IsSymbol(index, ")") ? 1 : 0;
            var space = sql[last..span.Start].ReplaceLineEndings("\n");
            if (hasQuery && depth == 0)
            {
                space = SpaceBefore(tokens, index, space, ref isList);
            }

            var text = sql[span.Start..span.End];
            result.Append(space).Append(text.StartsWith('"') ? WithoutQuotes(text) : text.Contains('\r', StringComparison.Ordinal) ? WithoutLineBreaks(text) : text);
            depth += tokens.IsSymbol(index, "(") ? 1 : 0;
            last = span.End;
        }

        return result.Append(sql.AsSpan(last)).ToString();
    }

    /// <summary>For a file with the line breaks of Windows. A value keeps its own ones.</summary>
    public static string WithCarriageReturns(string sql)
    {
        var tokens = PostgresSqlParser.Instance.Scan(SourceText.From(sql));
        var result = new StringBuilder(sql.Length);
        var last = 0;
        for (var index = 0; index < tokens.Count; index++)
        {
            var span = tokens[index].Span;
            var text = sql[span.Start..span.End];
            result.Append(sql[last..span.Start].ReplaceLineEndings("\r\n"))
                .Append(text.StartsWith('$') ? text.Replace("\n", "\r\n", StringComparison.Ordinal) : text.Contains('\n', StringComparison.Ordinal) ? WithoutLineBreaks(text) : text);
            last = span.End;
        }

        return result.Append(sql[last..].ReplaceLineEndings("\r\n")).ToString();
    }

    /// <summary>
    /// A text whose line breaks are written as <c>\n</c> and <c>\r</c>: an editor or Git can change those of a file.
    /// The body of a function is not concerned: for PGDT, it is the same with both.
    /// </summary>
    private static string WithoutLineBreaks(string text)
    {
        var isEscaped = text.StartsWith("E'", StringComparison.OrdinalIgnoreCase);
        if (!isEscaped && !text.StartsWith('\''))
        {
            return text.StartsWith('$') ? text.Replace("\r\n", "\n", StringComparison.Ordinal) : text;
        }

        return "E" + (isEscaped ? text[1..] : text.Replace("\\", "\\\\", StringComparison.Ordinal))
            .Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
    }

    /// <summary>A name with quotes only when SQL needs them, reserved words included.</summary>
    public static string WithoutQuotes(string quoted)
    {
        var name = quoted[1..^1];
        if (name.Length == 0 || SqlIdentifier.ToDisplay(name) != name)
        {
            return quoted;
        }

        var tokens = PostgresSqlParser.Instance.Scan(SourceText.From(name));
        return tokens.Count == 1 && tokens[0].Kind is SqlTokenKind.Identifier or SqlTokenKind.Keyword && tokens[0].KeywordCategory is SqlKeywordCategory.None or SqlKeywordCategory.Unreserved ? name : quoted;
    }

    private static string SpaceBefore(TokenList tokens, int index, string space, ref bool isList)
    {
        // A name between quotes is never a word here.
        if (IsAny(tokens, index, "SELECT"))
        {
            isList = true;
            return index == 0 ? space : "\n";
        }

        if (isList && index > 0 && (tokens.IsSymbol(index - 1, ",") || tokens.IsWord(index - 1, "SELECT")) && !tokens.IsWord(index, "DISTINCT"))
        {
            return "\n    ";
        }

        var isClause = (IsAny(tokens, index, Clauses) && !tokens.IsWord(index - 1, "DISTINCT")) || (IsAny(tokens, index, "GROUP", "ORDER") && tokens.IsWord(index + 1, "BY"));
        isList &= !isClause;
        var isJoin = !isList && ((IsAny(tokens, index, BeforeJoin) && !tokens.IsSymbol(index + 1, "(") && !IsAny(tokens, index - 1, BeforeJoin)) || (IsAny(tokens, index, "JOIN") && !IsAny(tokens, index - 1, [.. BeforeJoin, "OUTER"])));
        return isClause ? "\n" : isJoin ? "\n    " : space;
    }

    private static bool IsAny(TokenList tokens, int index, params string[] words) => Array.Exists(words, word => tokens.IsWord(index, word));
}
