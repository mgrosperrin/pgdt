using System.Collections.Immutable;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.LanguageServer.Editing;

/// <summary>
/// The statement around a place of a text, as tokens: the parser refuses a statement that is not finished. Inside the
/// body of a routine, it is the statement of the body.
/// </summary>
internal sealed class Cursor
{
    /// <summary>What starts a statement at the beginning of a line, when the one before has no semicolon.</summary>
    private static readonly string[] Starts = ["CREATE", "ALTER", "COMMENT", "GRANT", "REVOKE"];

    private readonly SourceText _source;
    private readonly TokenList _tokens;
    private readonly int[] _words;

    private Cursor(SourceText source, TokenList tokens, int[] words, int index, TextSpan word, int offset, Cursor? outer, int shift)
    {
        (_source, _tokens, _words, Index, Word, Outer) = (source, tokens, words, index, word.Shift(shift), outer);
        var prefix = source.Text.AsSpan(word.Start, offset - word.Start);
        IsQuoted = prefix is ['"', ..];
        Prefix = IsQuoted ? prefix.Trim('"').ToString().Replace("\"\"", "\"", StringComparison.Ordinal) : prefix.ToString();
        First = index;
        while (First > 0 && !IsEnd(First - 1) && !(First < index && IsStart(First)))
        {
            First--;
        }

        End = index;
        while (End < words.Length && !IsSymbol(End, ";") && !(End > index && IsStart(End)))
        {
            End++;
        }
    }

    /// <summary>The first word of the statement.</summary>
    public int First { get; }

    /// <summary>The word that is written now, or the one that comes next.</summary>
    public int Index { get; }

    /// <summary>After the last word of the statement.</summary>
    public int End { get; }

    /// <summary>What a proposal replaces, in the file.</summary>
    public TextSpan Word { get; }

    /// <summary>What the user already wrote of the word.</summary>
    public string Prefix { get; }

    public bool IsQuoted { get; }

    /// <summary>The statement that creates the routine, when this is its body.</summary>
    public Cursor? Outer { get; }

    /// <summary>Whether this is in a body in PL/pgSQL.</summary>
    public bool IsProcedural => Outer is { } outer && Enumerable.Range(outer.First, outer.End - outer.First).Any(index => outer.Is(index, "LANGUAGE") && outer.NameAt(index + 1) == "plpgsql");

    /// <summary>How many words the text has.</summary>
    public int Count => _words.Length;

    /// <summary>Finds what is around a place.</summary>
    /// <returns><see langword="null"/> in a comment or in a text, where a name means nothing.</returns>
    public static Cursor? Find(SourceText source, int offset) => Find(source, offset, null, 0, null);

    public bool Is(int index, string word) => index >= 0 && index < _words.Length && _tokens.IsWord(_words[index], word);

    public bool IsOneOf(int index, params ReadOnlySpan<string> words)
    {
        foreach (var word in words)
        {
            if (Is(index, word))
            {
                return true;
            }
        }

        return false;
    }

    public bool IsSymbol(int index, string symbol) => index >= 0 && index < _words.Length && _tokens.IsSymbol(_words[index], symbol);

    /// <summary>The name that a word writes. Not what is only a keyword.</summary>
    public string? NameAt(int index) => index >= 0 && index < _words.Length ? FileSymbols.NameAt(_tokens, _words[index]) : null;

    /// <summary>Whether a word can only be a name: <c>WHERE</c> is not the alias of a table.</summary>
    public bool IsPlainName(int index) => NameAt(index) is not null && _tokens[_words[index]] is { Kind: SqlTokenKind.Identifier } or { KeywordCategory: SqlKeywordCategory.Unreserved };

    public SqlTokenKind KindAt(int index) => _tokens[_words[index]].Kind;

    public string TextAt(int index) => _tokens.TextOf(_words[index]).ToString();

    /// <summary>The names with dots that end before a place: <c>app</c> in <c>app.us|</c>.</summary>
    public ImmutableArray<string> QualifierBefore(int index)
    {
        var parts = new Stack<string>();
        while (IsSymbol(index - 1, ".") && NameAt(index - 2) is { } name)
        {
            parts.Push(name);
            index -= 2;
        }

        return [.. parts];
    }

    /// <summary>The name that starts at a word, with its dots, and what comes after it.</summary>
    public (ImmutableArray<string> Parts, int Next) NameFrom(int index)
    {
        var parts = ImmutableArray.CreateBuilder<string>();
        while (NameAt(index) is { } name)
        {
            parts.Add(name);
            index++;
            if (!IsSymbol(index, "."))
            {
                break;
            }

            index++;
        }

        return (parts.ToImmutable(), index);
    }

    /// <summary>Whether the words of the user are in lower case: proposals follow.</summary>
    public bool IsLowerCase()
    {
        if (Prefix.Any(char.IsAsciiLetter))
        {
            return Prefix.First(char.IsAsciiLetter) is >= 'a' and <= 'z';
        }

        for (var index = Index - 1; index >= 0; index--)
        {
            if (KindAt(index) == SqlTokenKind.Keyword)
            {
                return char.IsAsciiLetterLower(TextAt(index)[0]);
            }
        }

        return Outer?.IsLowerCase() == true;
    }

    private static Cursor? Find(SourceText source, int offset, Cursor? outer, int shift, TextSpan? original)
    {
        var tokens = PostgresSqlParser.Instance.Scan(source);
        var touched = Enumerable.Range(0, tokens.Count).FirstOrDefault(index => tokens[index].Span.Start < offset && tokens[index].Span.End >= offset, -1);
        var word = new TextSpan(offset, 0);
        if (touched >= 0)
        {
            var span = tokens[touched].Span;
            var text = tokens.TextOf(touched);
            var isInside = offset < span.End;
            if (tokens[touched].Kind == SqlTokenKind.Comment && (isInside || text.StartsWith("--", StringComparison.Ordinal)))
            {
                return null;
            }

            if (text[0] == '"' && (tokens[touched].Kind == SqlTokenKind.Error || (isInside && !IsLetter(text[offset - span.Start]) && text[offset - span.Start] != '"')))
            {
                // An editor writes two quotes, and the user goes between. Otherwise the quote is not closed yet, or by the
                // next one, far from here. What is added is only for the scanner: the file does not have it.
                var isPair = text is "\"\"" && isInside;
                return original is not null ? null : Find(SourceText.From(source.Text.Insert(offset, isPair ? "x" : offset == span.Start + 1 ? "x\"" : "\"")), offset, outer, shift, TextSpan.FromBounds(span.Start, isPair ? span.End : offset));
            }

            if (text[0] == '$' && text[1..].IndexOf('$') is >= 0 and var end && offset >= span.Start + end + 2)
            {
                var start = span.Start + end + 2;
                var isClosed = tokens[touched].Kind == SqlTokenKind.StringLiteral;
                if (isClosed && offset > span.End - end - 2)
                {
                    return null;
                }

                var here = Create(new(span.Start, 0), touched);
                return Find(SourceText.From(source.GetText(TextSpan.FromBounds(start, isClosed ? span.End - end - 2 : source.Text.Length))), offset - start, here, shift + start, null);
            }

            switch (tokens[touched].Kind)
            {
                case SqlTokenKind.Identifier or SqlTokenKind.Keyword:
                    return Create(original ?? TextSpan.FromBounds(span.Start, text[0] == '"' ? span.End : offset), touched);
                case SqlTokenKind.StringLiteral or SqlTokenKind.Error when isInside:
                case SqlTokenKind.NumericLiteral or SqlTokenKind.Parameter:
                case SqlTokenKind.Error when text[0] is '\'' or '$' || text.StartsWith("/*", StringComparison.Ordinal):
                    return null;
            }
        }

        return Create(word, Enumerable.Range(0, tokens.Count).FirstOrDefault(index => tokens[index].Span.Start >= offset, tokens.Count));

        Cursor Create(TextSpan typed, int index)
        {
            var words = Enumerable.Range(0, tokens.Count).Where(token => tokens[token].Kind != SqlTokenKind.Comment).ToArray();
            return new(source, tokens, words, words.Count(token => token < index), typed, offset, outer, shift);
        }

        static bool IsLetter(char character) => char.IsLetterOrDigit(character) || character is '_' or '$';
    }

    /// <summary>Whether a statement cannot go on before this word.</summary>
    private bool IsEnd(int index) => IsSymbol(index, ";")
        || (Outer is not null && (IsOneOf(index, "THEN", "LOOP", "BEGIN", "DECLARE") || (Is(index, "ELSE") && !IsInCase(index))) && !(Is(index, "THEN") && IsInCase(index)));

    private bool IsInCase(int index)
    {
        for (var (before, depth) = (index - 1, 0); before >= 0 && !IsSymbol(before, ";"); before--)
        {
            if (Is(before, "END"))
            {
                depth++;
            }
            else if (Is(before, "CASE") && depth-- == 0)
            {
                return true;
            }
        }

        return false;
    }

    private bool IsStart(int index) => Outer is null && Array.Exists(Starts, word => Is(index, word)) && _tokens[_words[index]].Span.Start is var start && (start == 0 || _source.Text[start - 1] == '\n');
}
