using Google.Protobuf;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Parsing;

/// <summary>
/// The parser of PostgreSQL itself, through libpg_query (ADR 0008). The only type, with the scanner and the PL/pgSQL
/// reader of this project, that calls the native library.
/// </summary>
public sealed class PostgresSqlParser : ISqlParser
{
    /// <summary>The shared instance.</summary>
    public static PostgresSqlParser Instance { get; } = new();

    /// <summary>The PostgreSQL major version of the grammar. Newer syntax is a syntax error.</summary>
    public const int GrammarVersion = 18;

    /// <inheritdoc />
    public ParsedScript ParseScript(SourceText text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var tokens = new Lazy<TokenList>(() => SqlScanner.Scan(text));
        var script = new ParsedScript(text, tokens);

        // Almost every script is valid: parse it whole, and look at statements one by one only when it is not.
        var whole = Parse(text.Text);
        if (whole.TryGetValue(out var tree, out var error))
        {
            script.Statements = CreateStatements(script, tree, new(0, text.Length));
            return script;
        }

        var statements = new List<ParsedStatement>();
        var errors = new List<SqlSyntaxError>();
        foreach (var span in StatementSplitter.Split(tokens.Value))
        {
            if (Parse(text.GetText(span)).TryGetValue(out var statementTree, out var statementError))
            {
                statements.AddRange(CreateStatements(script, statementTree, span));
            }
            else
            {
                errors.Add(CreateError(text, span, statementError));
            }
        }

        if (errors.Count == 0)
        {
            // Each statement parses alone but not the whole: never report an invalid script as valid.
            errors.Add(CreateError(text, new(0, text.Length), error));
        }

        script.Statements = statements;
        script.Errors = errors;
        return script;
    }

    /// <summary>
    /// The only statement of a text, or <see langword="null"/> when it is not valid or has another number of them. For
    /// a fragment whose places do not matter: it does not split the text into tokens, which takes as long as to parse it.
    /// </summary>
    public static IMessage? ParseStatement(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Parse(text).TryGetValue(out var tree, out _) && tree.Stmts is [var statement] ? statement.Stmt.Unwrap() ?? statement.Stmt : null;
    }

    /// <inheritdoc />
    public TokenList Scan(SourceText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return SqlScanner.Scan(text);
    }

    /// <inheritdoc />
    public IReadOnlyList<TextSpan> Split(SourceText text) => StatementSplitter.Split(Scan(text));

    /// <inheritdoc />
    public PlpgsqlParseResult ParsePlpgsql(ParsedStatement statement) => NativeThreads.Run(() => PlpgsqlReader.Parse(statement));

    /// <inheritdoc />
    public string Deparse(IMessage node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Deparser.Deparse(node);
    }

    private static Result<ParseResult> Parse(string sql) => NativeThreads.Run(() => Parser.Parse(sql, ParserOptions.Default));

    /// <param name="script">The script.</param>
    /// <param name="tree">The parse tree of the script, or of a part of it.</param>
    /// <param name="part">Where that part is.</param>
    private static List<ParsedStatement> CreateStatements(ParsedScript script, ParseResult tree, TextSpan part)
    {
        var source = script.Source;
        var utf8Base = source.GetUtf8Offset(part.Start);
        var statements = new List<ParsedStatement>(tree.Stmts.Count);
        foreach (var raw in tree.Stmts)
        {
            // A length of zero means "up to the end of the parsed text".
            var first = source.GetOffsetFromUtf8(utf8Base + raw.StmtLocation);
            var end = raw.StmtLen == 0
                ? part.End
                : source.GetOffsetFromUtf8(utf8Base + raw.StmtLocation + raw.StmtLen);
            statements.Add(new(script, raw.Stmt, TrimToTokens(script, first, end), utf8Base));
        }

        return statements;
    }

    /// <summary>Removes the spaces and comments around a statement, and its semicolon.</summary>
    private static TextSpan TrimToTokens(ParsedScript script, int start, int end)
    {
        var tokens = script.Tokens;
        var first = tokens.IndexAt(start);
        while (first < tokens.Count && tokens[first].Kind == SqlTokenKind.Comment)
        {
            first++;
        }

        var last = tokens.IndexAt(end);
        last = last < tokens.Count && tokens[last].Span.Start < end ? last : last - 1;
        while (last > first && (tokens[last].Kind == SqlTokenKind.Comment || tokens.IsSymbol(last, ";")))
        {
            last--;
        }

        return TextSpan.FromBounds(tokens[first].Span.Start, tokens[last].Span.End);
    }

    private static SqlSyntaxError CreateError(SourceText source, TextSpan part, Error error)
    {
        var text = source.GetText(part);
        var message = error.Message ?? "";
        var kind = ClassifyError(text, message);
        if (kind == SqlSyntaxErrorKind.NulCharacter)
        {
            return new(kind, message, new(part.Start + text.IndexOf('\0', StringComparison.Ordinal), 1));
        }

        var offset = error.GetCursorCharOffset(text);
        if (offset < 0 || offset >= text.Length)
        {
            return new(kind, message, kind == SqlSyntaxErrorKind.TooComplex ? part : new(part.End, 0));
        }

        var tokens = SqlScanner.Scan(SourceText.From(text));
        var index = tokens.IndexAt(offset);
        return new(kind, message, index < tokens.Count ? tokens[index].Span.Shift(part.Start) : new(part.End, 0));
    }

    private static SqlSyntaxErrorKind ClassifyError(string text, string message)
    {
        if (text.Contains('\0', StringComparison.Ordinal))
        {
            return SqlSyntaxErrorKind.NulCharacter;
        }

        return IsTooComplex(message) ? SqlSyntaxErrorKind.TooComplex : SqlSyntaxErrorKind.Syntax;
    }

    internal static bool IsTooComplex(string message) => message.StartsWith("memory exhausted", StringComparison.Ordinal)
        || message.StartsWith("stack depth limit", StringComparison.Ordinal)
        || message.StartsWith("parse tree is nested", StringComparison.Ordinal);
}
