using System.Collections;
using PGDT.Text;

namespace PGDT.Parsing;

/// <summary>The tokens of a text, in order.</summary>
public sealed class TokenList : IReadOnlyList<SqlToken>
{
    private readonly IReadOnlyList<SqlToken> _tokens;

    internal TokenList(SourceText source, IReadOnlyList<SqlToken> tokens, IReadOnlyList<SqlSyntaxError> errors)
    {
        Source = source;
        _tokens = tokens;
        Errors = errors;
    }

    /// <summary>The text the tokens come from.</summary>
    public SourceText Source { get; }

    /// <summary>One error for each <see cref="SqlTokenKind.Error"/> token.</summary>
    public IReadOnlyList<SqlSyntaxError> Errors { get; }

    /// <inheritdoc />
    public int Count => _tokens.Count;

    /// <inheritdoc />
    public SqlToken this[int index] => _tokens[index];

    /// <summary>
    /// The index of the token that contains an offset, or of the next one when the offset is between two tokens.
    /// Returns <see cref="Count"/> when no token follows.
    /// </summary>
    public int IndexAt(int offset)
    {
        var low = 0;
        var high = _tokens.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_tokens[middle].Span.End <= offset)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    /// <summary>Whether a token is a given word, ignoring case. A quoted name never matches.</summary>
    public bool IsWord(int index, string word) =>
        index >= 0 && index < Count
        && _tokens[index].Kind is SqlTokenKind.Keyword or SqlTokenKind.Identifier
        && TextOf(index).Equals(word, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a token is a given operator or punctuation.</summary>
    public bool IsSymbol(int index, string symbol) =>
        index >= 0 && index < Count
        && _tokens[index].Kind is SqlTokenKind.Operator or SqlTokenKind.Punctuation
        && TextOf(index).SequenceEqual(symbol);

    /// <summary>The characters of a token.</summary>
    public ReadOnlySpan<char> TextOf(int index) =>
        Source.Text.AsSpan(_tokens[index].Span.Start, _tokens[index].Span.Length);

    /// <inheritdoc />
    public IEnumerator<SqlToken> GetEnumerator() => _tokens.GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
