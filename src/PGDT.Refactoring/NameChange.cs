using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.Refactoring;

/// <summary>Something that gets another name, as the scripts can write it.</summary>
/// <param name="From">The old id.</param>
/// <param name="To">The new id.</param>
/// <param name="IsLabel">Whether scripts write it as a text, such as a value of an enumeration.</param>
internal sealed record NameChange(ElementId From, ElementId To, bool IsLabel)
{
    private string OldName => From.Name.Name;

    /// <summary>Whether only the schema changes.</summary>
    private bool IsMove => OldName == To.Name.Name;

    public static NameChange Create(ElementKindRegistry kinds, ElementId from, ElementId to) => new(from, to, kinds.FindPart(from.Kind) is not null);

    /// <summary>The place that a token gives to the name, if it can be about it, and what to write there.</summary>
    /// <returns><c>IsLikely</c> tells whether to try with this change first.</returns>
    public (TextSpan Span, string NewText, bool IsLikely)? Find(TokenList tokens, int index)
    {
        var token = tokens[index];
        if (token.Kind == SqlTokenKind.StringLiteral)
        {
            return FindInText(tokens.TextOf(index).ToString()) is { } text ? (token.Span, SqlLiteral.Quote(text), false) : null;
        }

        if (IsLabel || NameOf(tokens, index) != OldName)
        {
            return null;
        }

        var hasQualifier = tokens.IsSymbol(index - 1, ".");
        if (From.Name.Parts.Length == 1)
        {
            // A schema comes before a dot, except where it is what the statement is about.
            return hasQualifier ? null : (token.Span, Write(To.Name.Name), tokens.IsSymbol(index + 1, ".") || tokens.IsWord(index - 1, "SCHEMA") || tokens.IsWord(index - 1, "EXISTS"));
        }

        if (!IsMove)
        {
            // A keyword is most often itself: name, type, value.
            return (token.Span, Write(To.Name.Name), token.Kind == SqlTokenKind.Identifier || hasQualifier || tokens.IsSymbol(index + 1, "."));
        }

        var (oldSchema, newSchema) = (From.Name.Parts[0], Write(To.Name.Parts[0]));
        return !hasQualifier ? (new(token.Span.Start, 0), newSchema + ".", false)
            : index >= 2 && NameOf(tokens, index - 2) == oldSchema ? (tokens[index - 2].Span, newSchema, true)
            : null;
    }

    /// <summary>A name in a text, as in <c>'app.order_id_seq'::regclass</c>.</summary>
    private string? FindInText(string literal)
    {
        // Other sorts of texts have escapes, or are the body of a routine.
        if (literal is not ['\'', .., '\''])
        {
            return null;
        }

        var text = literal[1..^1].Replace("''", "'", StringComparison.Ordinal);
        if (IsLabel)
        {
            return text == OldName ? To.Name.Name : null;
        }

        if (!QualifiedName.TryParse(text, out var name))
        {
            return null;
        }

        var place = From.Name.Parts.Length == 1 ? 0 : name.Parts.Length - 1;
        return name.Parts[place] != OldName || (From.Name.Parts.Length == 1 && name.Parts.Length == 1) ? null
            : !IsMove ? new QualifiedName(name.Parts.SetItem(place, To.Name.Name)).ToString()
            : name.Parts.Length == 1 || name.Parts[0] == From.Name.Parts[0] ? new QualifiedName(To.Name.Parts[0], OldName).ToString()
            : null;
    }

    /// <summary>
    /// The new label for the old one. In <c>state = 'new'</c>, only the compiler knows whether the text is a label: it
    /// reports the ones that no longer exist.
    /// </summary>
    public string Follow(string word) => IsLabel && word == SqlLiteral.Quote(OldName) ? SqlLiteral.Quote(To.Name.Name) : word;

    private static string? NameOf(TokenList tokens, int index) =>
        tokens[index] is { Kind: SqlTokenKind.Identifier } or { Kind: SqlTokenKind.Keyword, KeywordCategory: not SqlKeywordCategory.Reserved }
        && QualifiedName.TryParse(tokens.TextOf(index).ToString(), out var name) && name.Parts.Length == 1 ? name.Name : null;

    /// <summary>A name with quotes only when SQL needs them.</summary>
    private static string Write(string name)
    {
        var text = SqlIdentifier.ToDisplay(name);
        return PostgresSqlParser.Instance.Scan(SourceText.From(text)) is [{ Kind: SqlTokenKind.Identifier } or { KeywordCategory: SqlKeywordCategory.Unreserved }] ? text : SqlIdentifier.Quote(name);
    }
}
