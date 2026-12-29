using PGDT.Parsing;

namespace PGDT.LanguageServer;

/// <summary>The names that a routine gives to its arguments and to its variables: they hide those of columns.</summary>
internal static class RoutineNames
{
    /// <summary>The last part of the name of the routine that a statement creates, or <see langword="null"/> when it creates none.</summary>
    public static string? NameOf(TokenList tokens, int first) => Find(tokens, first) is { } name ? FileSymbols.NameAt(tokens, EndOfName(tokens, name)) : null;

    /// <summary>The places of the names of the arguments, and of the columns after <c>RETURNS TABLE</c>.</summary>
    public static IEnumerable<int> Arguments(TokenList tokens, int first, int end)
    {
        if (Find(tokens, first) is not { } name)
        {
            yield break;
        }

        var opening = EndOfName(tokens, name) + 1;
        for (var index = opening; index < end; index++)
        {
            if (index == opening || (tokens.IsWord(index - 1, "TABLE") && tokens.IsWord(index - 2, "RETURNS")))
            {
                foreach (var argument in InList(tokens, index, end))
                {
                    yield return argument;
                }
            }
        }
    }

    /// <summary>The names that a body in PL/pgSQL declares.</summary>
    public static IEnumerable<string> Variables(TokenList body)
    {
        var isDeclaration = false;
        for (var index = 0; index < body.Count; index++)
        {
            if (((isDeclaration && (body.IsWord(index - 1, "DECLARE") || body.IsSymbol(index - 1, ";"))) || (body.IsWord(index - 1, "FOR") && body.IsWord(index + 1, "IN"))) && FileSymbols.NameAt(body, index) is { } name)
            {
                yield return name;
            }

            isDeclaration = body.IsWord(index, "DECLARE") || (isDeclaration && !body.IsWord(index, "BEGIN"));
        }
    }

    private static int? Find(TokenList tokens, int first)
    {
        for (var index = first + 1; tokens.IsWord(first, "CREATE") && index < first + 4; index++)
        {
            if (tokens.IsWord(index, "FUNCTION") || tokens.IsWord(index, "PROCEDURE"))
            {
                return index + 1;
            }
        }

        return null;
    }

    private static int EndOfName(TokenList tokens, int index)
    {
        while (tokens.IsSymbol(index + 1, "."))
        {
            index += 2;
        }

        return index;
    }

    private static IEnumerable<int> InList(TokenList tokens, int opening, int end)
    {
        if (!tokens.IsSymbol(opening, "("))
        {
            yield break;
        }

        for (var (index, depth, isStart) = (opening + 1, 1, true); index < end && depth > 0; index++)
        {
            if (isStart)
            {
                index = tokens.IsWord(index, "IN") || tokens.IsWord(index, "OUT") || tokens.IsWord(index, "INOUT") || tokens.IsWord(index, "VARIADIC") ? index + 1 : index;

                // A word alone is a type.
                if (FileSymbols.NameAt(tokens, index) is not null && FileSymbols.NameAt(tokens, index + 1) is not null)
                {
                    yield return index;
                }
            }

            depth += tokens.IsSymbol(index, "(") ? 1 : tokens.IsSymbol(index, ")") ? -1 : 0;
            isStart = depth == 1 && tokens.IsSymbol(index, ",");
        }
    }
}
