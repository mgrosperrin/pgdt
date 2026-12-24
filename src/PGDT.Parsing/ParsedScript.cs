using Google.Protobuf;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Parsing;

/// <summary>The statements and syntax errors of a script.</summary>
public sealed class ParsedScript
{
    private readonly Lazy<TokenList> _tokens;

    internal ParsedScript(SourceText source, Lazy<TokenList> tokens)
    {
        Source = source;
        _tokens = tokens;
    }

    /// <summary>The text that was parsed.</summary>
    public SourceText Source { get; }

    /// <summary>The statements that parsed, in order.</summary>
    public IReadOnlyList<ParsedStatement> Statements { get; internal set; } = [];

    /// <summary>The errors, in order: at most one per statement.</summary>
    public IReadOnlyList<SqlSyntaxError> Errors { get; internal set; } = [];

    /// <summary>The tokens of the whole script, computed on first use.</summary>
    public TokenList Tokens => _tokens.Value;
}

/// <summary>A statement that parsed.</summary>
public sealed class ParsedStatement
{
    private readonly int _utf8Base;

    internal ParsedStatement(ParsedScript script, Node node, TextSpan span, int utf8Base)
    {
        Script = script;
        Node = node;
        Span = span;
        _utf8Base = utf8Base;
    }

    /// <summary>The script the statement belongs to.</summary>
    public ParsedScript Script { get; }

    /// <summary>The parse tree. <see cref="Statement"/> gives the statement itself.</summary>
    public Node Node { get; }

    /// <summary>The statement node, such as a <c>CreateStmt</c>: match on its type.</summary>
    public IMessage Statement => Node.Unwrap() ?? Node;

    /// <summary>From the first token to the last, without the semicolon.</summary>
    public TextSpan Span { get; }

    /// <summary>The statement as written.</summary>
    public string Text => Script.Source.GetText(Span);

    /// <summary>
    /// The token at the <c>Location</c> of a node of this statement, or <see langword="null"/> when the parser
    /// recorded no location (a negative number).
    /// </summary>
    /// <remarks>
    /// The parser records where a node starts, in UTF-8 bytes, and never where it ends. Always convert a location
    /// through the statement it comes from.
    /// </remarks>
    public TextSpan? GetTokenSpan(int nodeLocation)
    {
        var index = TokenIndexAt(nodeLocation);
        return index is null ? null : Script.Tokens[index.Value].Span;
    }

    /// <summary>
    /// The name that starts at the <c>Location</c> of a node, with its qualifiers: <c>app.orders</c> rather than
    /// <c>app</c>. Same as <see cref="GetTokenSpan"/> when no dot follows.
    /// </summary>
    public TextSpan? GetNameSpan(int nodeLocation)
    {
        if (TokenIndexAt(nodeLocation) is not { } first)
        {
            return null;
        }

        var tokens = Script.Tokens;
        return TextSpan.FromBounds(tokens[first].Span.Start, tokens[QualifiedName.LastToken(tokens, first)].Span.End);
    }

    /// <summary>
    /// The name that follows a key word, for the many statements whose tree has no location for it:
    /// <c>GetNameSpanAfter("SCHEMA")</c> is <c>app</c> in <c>CREATE SCHEMA IF NOT EXISTS app</c>. The whole statement
    /// when the word is not there.
    /// </summary>
    public TextSpan GetNameSpanAfter(string keyword)
    {
        var tokens = Script.Tokens;
        var words = Enumerable.Range(0, tokens.Count).Skip(tokens.IndexAt(Span.Start))
            .TakeWhile(index => tokens[index].Span.Start < Span.End)
            .Where(index => tokens[index].Kind != SqlTokenKind.Comment)
            .SkipWhile(index => !tokens.IsWord(index, keyword)).Skip(1).Take(4).ToArray();
        var first = words switch
        {
            [var @if, var not, var exists, var name] when tokens.IsWord(@if, "IF") && tokens.IsWord(not, "NOT") && tokens.IsWord(exists, "EXISTS") => name,
            [var next, ..] => next,
            _ => -1,
        };
        return first < 0 ? Span : TextSpan.FromBounds(tokens[first].Span.Start, tokens[QualifiedName.LastToken(tokens, first)].Span.End);
    }

    private int? TokenIndexAt(int nodeLocation)
    {
        if (nodeLocation < 0)
        {
            return null;
        }

        var index = Script.Tokens.IndexAt(Script.Source.GetOffsetFromUtf8(_utf8Base + nodeLocation));
        return index < Script.Tokens.Count ? index : null;
    }
}
