using PGDT.Text;
using PgSqlParser;

namespace PGDT.Parsing;

/// <summary>
/// The outcome of parsing a PL/pgSQL body. Exactly one of <see cref="Function"/>, <see cref="Error"/> and
/// <see cref="UnsupportedReason"/> is set.
/// </summary>
public sealed record PlpgsqlParseResult
{
    private readonly RoutineText _body;

    internal PlpgsqlParseResult(RoutineText body, TokenList tokens, IReadOnlyList<PlpgsqlVariable> variables)
    {
        _body = body;
        Tokens = tokens;
        Variables = variables;
    }

    /// <summary>The parsed body.</summary>
    public PlpgsqlFunction? Function { get; internal init; }

    /// <summary>What is wrong with the body: PostgreSQL would refuse to create the routine.</summary>
    public SqlSyntaxError? Error { get; internal init; }

    /// <summary>
    /// Why the body cannot be analysed although it may be valid. This is a limit of the parser: never report it as a
    /// mistake in the user's code.
    /// </summary>
    public string? UnsupportedReason { get; internal init; }

    /// <summary>
    /// The variables of the <c>DECLARE</c> sections, in order, except cursors and aliases. Take types from here: the
    /// tree in <see cref="Function"/> has none for a record, and a temporary name for some other variables.
    /// </summary>
    public IReadOnlyList<PlpgsqlVariable> Variables { get; }

    /// <summary>The text of the body, as the server reads it.</summary>
    public string Content => _body.Content;

    /// <summary>The tokens of <see cref="Content"/>.</summary>
    internal TokenList Tokens { get; }

    /// <summary>The line of the script for a <c>lineno</c> of the parse tree, which counts from the body's start.</summary>
    public TextSpan GetLineSpan(int lineNumber) => _body.GetLineSpan(lineNumber);
}

/// <summary>A variable declared in a PL/pgSQL body.</summary>
/// <param name="Name">The name, folded to lower case unless it is quoted, as <c>refname</c> has it in the tree.</param>
/// <param name="TypeName">The type as written, such as <c>app.orders.id%TYPE</c> or <c>app.status[]</c>.</param>
/// <param name="TypeSpan">Where the type is in the script.</param>
public sealed record PlpgsqlVariable(string Name, string TypeName, TextSpan TypeSpan)
{
    /// <summary>Where the type is in <see cref="PlpgsqlParseResult.Content"/>.</summary>
    public TextSpan BodySpan { get; init; }

    /// <summary>The name after <c>COLLATE</c>, as written, or <see langword="null"/>.</summary>
    public string? Collation { get; init; }

    /// <summary>Where <see cref="Collation"/> is in <see cref="PlpgsqlParseResult.Content"/>.</summary>
    public TextSpan CollationSpan { get; init; }
}
