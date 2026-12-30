using Google.Protobuf;
using PGDT.Text;

namespace PGDT.Parsing;

/// <summary>Reads PostgreSQL SQL. Implementations are stateless and thread-safe.</summary>
/// <remarks>Invalid SQL is an ordinary result, never an exception.</remarks>
public interface ISqlParser
{
    /// <summary>
    /// Parses a script. A syntax error in one statement does not hide the others: every statement that parses is
    /// returned, along with one error for each that does not. Only an unclosed quote or comment hides what follows it.
    /// </summary>
    ParsedScript ParseScript(SourceText text);

    /// <summary>
    /// Splits a text into tokens, comments included. Works on invalid SQL: what cannot be read becomes an
    /// <see cref="SqlTokenKind.Error"/> token.
    /// </summary>
    TokenList Scan(SourceText text);

    /// <summary>
    /// Finds the statements of a script without parsing them, separated by the semicolons that are outside quotes,
    /// comments, rule actions and <c>BEGIN ATOMIC</c> bodies. Statements made only of comments are left out.
    /// </summary>
    IReadOnlyList<TextSpan> Split(SourceText text);

    /// <summary>Parses the body of a <c>CREATE FUNCTION</c> or <c>CREATE PROCEDURE</c> written in PL/pgSQL.</summary>
    /// <exception cref="ArgumentException">The statement is not a routine with a PL/pgSQL body.</exception>
    PlpgsqlParseResult ParsePlpgsql(ParsedStatement statement);

    /// <summary>
    /// Writes a node back as SQL, in the parser's own style and without comments. The node is a statement, an
    /// expression, a type name, or a part of a query that is SQL on its own.
    /// </summary>
    /// <exception cref="ArgumentException">The node cannot be written as SQL on its own.</exception>
    /// <exception cref="TooComplexStatementException">The node has too many levels.</exception>
    string Deparse(IMessage node);
}
