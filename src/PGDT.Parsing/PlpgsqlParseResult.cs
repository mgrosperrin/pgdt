using PGDT.Text;
using PgSqlParser;

namespace PGDT.Parsing;

/// <summary>
/// The outcome of parsing a PL/pgSQL body. Exactly one of <see cref="Function"/>, <see cref="Error"/> and
/// <see cref="UnsupportedReason"/> is set.
/// </summary>
public sealed class PlpgsqlParseResult
{
    private readonly SourceText _source;
    private readonly TextSpan _body;
    private readonly IReadOnlyDictionary<string, string> _typeNames;

    internal PlpgsqlParseResult(SourceText source, TextSpan body, IReadOnlyDictionary<string, string> typeNames)
    {
        _source = source;
        _body = body;
        _typeNames = typeNames;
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
    /// The type of a variable as the source writes it, from the <c>typname</c> of its <c>PLpgSQL_type</c> node.
    /// </summary>
    /// <remarks>
    /// The parser cannot read a type name qualified by a schema, so those are parsed under a temporary name. Always
    /// read type names through this method.
    /// </remarks>
    public string GetTypeName(string typname)
    {
        ArgumentNullException.ThrowIfNull(typname);
        foreach (var (temporary, original) in _typeNames)
        {
            // The parser adds "[]" to the name of an array type.
            if (typname.StartsWith(temporary, StringComparison.Ordinal)
                && (typname.Length == temporary.Length || !char.IsAsciiDigit(typname[temporary.Length])))
            {
                return original + typname[temporary.Length..];
            }
        }

        return typname;
    }

    /// <summary>The line of the script for a <c>lineno</c> of the parse tree, which counts from the body's start.</summary>
    public TextSpan GetLineSpan(int lineNumber)
    {
        var line = _source.GetLinePosition(_body.Start).Line + Math.Max(1, lineNumber) - 1;
        var last = _source.GetLinePosition(_body.End).Line;
        var span = _source.GetLineSpan(Math.Min(line, last));

        // Only the part of the line that belongs to the body, without the spaces around it.
        var start = Math.Max(span.Start, _body.Start);
        var end = Math.Min(span.End, _body.End);
        while (start < end && char.IsWhiteSpace(_source.Text[start]))
        {
            start++;
        }

        while (end > start && char.IsWhiteSpace(_source.Text[end - 1]))
        {
            end--;
        }

        return TextSpan.FromBounds(start, Math.Max(start, end));
    }
}
