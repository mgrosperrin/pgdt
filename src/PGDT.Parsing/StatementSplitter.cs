using PGDT.Text;

namespace PGDT.Parsing;

/// <summary>
/// Cuts a script at the semicolons that end a statement. Follows the rules of psql, the reference for this:
/// parentheses protect semicolons, and so does a <c>BEGIN ATOMIC ... END</c> body, where <c>CASE ... END</c> nests.
/// </summary>
/// <remarks>The splitter of the parser library is not used: it cuts <c>BEGIN ATOMIC</c> bodies.</remarks>
internal static class StatementSplitter
{
    public static IReadOnlyList<TextSpan> Split(TokenList tokens)
    {
        var statements = new List<TextSpan>();
        var first = -1;
        var last = -1;
        var parentheses = 0;
        var blocks = 0;
        var isRoutine = false;

        for (var index = 0; index < tokens.Count; index++)
        {
            if (tokens[index].Kind == SqlTokenKind.Comment)
            {
                continue;
            }

            if (parentheses == 0 && blocks == 0 && tokens.IsSymbol(index, ";"))
            {
                AddStatement();
                first = -1;
                continue;
            }

            if (first < 0)
            {
                first = index;
                isRoutine = StartsRoutine(tokens, index);
            }

            last = index;

            if (tokens.IsSymbol(index, "("))
            {
                parentheses++;
            }
            else if (tokens.IsSymbol(index, ")"))
            {
                parentheses = Math.Max(0, parentheses - 1);
            }
            else if (isRoutine && parentheses == 0)
            {
                if (blocks == 0 ? StartsAtomicBody(tokens, index) : tokens.IsWord(index, "case"))
                {
                    blocks++;
                }
                else if (blocks > 0 && tokens.IsWord(index, "end"))
                {
                    blocks--;
                }
            }
        }

        AddStatement();
        return statements;

        void AddStatement()
        {
            if (first >= 0)
            {
                statements.Add(TextSpan.FromBounds(tokens[first].Span.Start, tokens[last].Span.End));
            }
        }
    }

    private static bool StartsAtomicBody(TokenList tokens, int index) =>
        tokens.IsWord(index, "begin") && tokens.IsWord(QualifiedName.NextSignificant(tokens, index), "atomic");

    private static bool StartsRoutine(TokenList tokens, int index)
    {
        if (!tokens.IsWord(index, "create"))
        {
            return false;
        }

        var next = QualifiedName.NextSignificant(tokens, index);
        if (tokens.IsWord(next, "or"))
        {
            next = QualifiedName.NextSignificant(tokens, QualifiedName.NextSignificant(tokens, next));
        }

        return tokens.IsWord(next, "function") || tokens.IsWord(next, "procedure");
    }
}
