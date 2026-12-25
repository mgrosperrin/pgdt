using PGDT.Text;

namespace PGDT.Parsing;

/// <summary>
/// Cuts a script at the semicolons that end a statement. Two statements contain semicolons of their own: the actions
/// of <c>CREATE RULE</c>, in parentheses, and the <c>BEGIN ATOMIC ... END</c> body of a routine. The commands of psql,
/// which start with a backslash, end with their line.
/// </summary>
/// <remarks>
/// The splitter of the parser library is not used: it cuts <c>BEGIN ATOMIC</c> bodies. Unlike psql, a missing
/// parenthesis does not swallow the statements that follow, and <c>end</c> can be the name of a column.
/// </remarks>
public static class StatementSplitter
{
    /// <summary>The statements, without the semicolon after each.</summary>
    public static IReadOnlyList<TextSpan> Split(TokenList tokens)
    {
        var statements = new List<TextSpan>();
        var first = -1;
        var last = -1;
        var parentheses = 0;
        var blocks = 0;
        var isRoutine = false;
        var isRule = false;
        var endOfLine = -1;

        for (var index = 0; index < tokens.Count; index++)
        {
            if (tokens[index].Kind == SqlTokenKind.Comment)
            {
                continue;
            }

            if (endOfLine >= 0)
            {
                // A command of psql ends with its line, and what follows is SQL again.
                if (tokens[index].Span.Start < endOfLine)
                {
                    last = index;
                    continue;
                }

                AddStatement();
                first = endOfLine = -1;
            }

            // Nothing in SQL starts with a backslash, so this is a command even in the middle of a statement.
            if (tokens.TextOf(index).StartsWith('\\'))
            {
                AddStatement();
                var rest = tokens.Source.Text.AsSpan(tokens[index].Span.Start).IndexOfAny('\r', '\n');
                endOfLine = rest < 0 ? tokens.Source.Length : tokens[index].Span.Start + rest;
                first = last = index;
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
                var kind = CreatedObject(tokens, index);
                isRoutine = tokens.IsWord(kind, "function") || tokens.IsWord(kind, "procedure");
                isRule = tokens.IsWord(kind, "rule");
                parentheses = blocks = 0;
            }

            var previous = last;
            last = index;

            if (isRule)
            {
                parentheses += tokens.IsSymbol(index, "(") ? 1 : 0;
                parentheses -= tokens.IsSymbol(index, ")") && parentheses > 0 ? 1 : 0;
            }
            else if (isRoutine && blocks == 0)
            {
                blocks = StartsAtomicBody(tokens, index) ? 1 : 0;
            }
            else if (isRoutine && !tokens.IsSymbol(previous, ".") && !tokens.IsWord(previous, "as"))
            {
                // Block 1 is the body, whose END starts a statement; the others are CASE expressions. An END before a
                // semicolon also closes the body: a forgotten semicolon must not swallow the rest of the script.
                if (tokens.IsWord(index, "case"))
                {
                    blocks++;
                }
                else if (tokens.IsWord(index, "end")
                    && (blocks > 1 || tokens.IsSymbol(previous, ";") || tokens.IsWord(previous, "atomic")
                        || QualifiedName.NextSignificant(tokens, index) is var next && (next == tokens.Count || tokens.IsSymbol(next, ";"))))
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

    /// <summary>The index of the word that follows <c>CREATE</c> or <c>CREATE OR REPLACE</c>, or -1.</summary>
    private static int CreatedObject(TokenList tokens, int index)
    {
        if (!tokens.IsWord(index, "create"))
        {
            return -1;
        }

        var next = QualifiedName.NextSignificant(tokens, index);
        if (tokens.IsWord(next, "or"))
        {
            next = QualifiedName.NextSignificant(tokens, QualifiedName.NextSignificant(tokens, next));
        }

        return next;
    }
}
