using PGDT.Text;

namespace PGDT.Parsing;

/// <summary>Why a text could not be parsed.</summary>
public enum SqlSyntaxErrorKind
{
    /// <summary>PostgreSQL's grammar rejects the text.</summary>
    Syntax,

    /// <summary>The text contains a NUL character, which PostgreSQL never accepts.</summary>
    NulCharacter,

    /// <summary>The text is nested too deeply for the parser. It may still be valid PostgreSQL.</summary>
    TooComplex,
}

/// <summary>A place where parsing failed.</summary>
/// <param name="Kind">Why it failed.</param>
/// <param name="Detail">The words of the PostgreSQL parser, always in English.</param>
/// <param name="Span">The offending token, or an empty span at the end of the text.</param>
public sealed record SqlSyntaxError(SqlSyntaxErrorKind Kind, string Detail, TextSpan Span);
