namespace PGDT.Parsing;

/// <summary>Reads <c>a.b.c</c> in a token list.</summary>
internal static class QualifiedName
{
    /// <summary>The index of the last token of the name that starts at a token; comments may separate the parts.</summary>
    public static int LastToken(TokenList tokens, int first)
    {
        var last = first;
        while (true)
        {
            var dot = NextSignificant(tokens, last);
            var part = NextSignificant(tokens, dot);
            if (!tokens.IsSymbol(dot, ".") || part >= tokens.Count || !IsNamePart(tokens[part].Kind))
            {
                return last;
            }

            last = part;
        }
    }

    /// <summary>The index of the next token that is not a comment, or the token count.</summary>
    public static int NextSignificant(TokenList tokens, int index)
    {
        do
        {
            index++;
        }
        while (index < tokens.Count && tokens[index].Kind == SqlTokenKind.Comment);

        return Math.Min(index, tokens.Count);
    }

    public static bool IsNamePart(SqlTokenKind kind) => kind is SqlTokenKind.Identifier or SqlTokenKind.Keyword;
}
