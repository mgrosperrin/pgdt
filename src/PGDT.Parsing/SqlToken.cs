using PGDT.Text;

namespace PGDT.Parsing;

/// <summary>What a token is.</summary>
public enum SqlTokenKind
{
    /// <summary>A character sequence that is not a token, such as an unterminated string.</summary>
    Error,

    /// <summary>A word that means something to PostgreSQL. Most of them can still be used as names.</summary>
    Keyword,

    /// <summary>A name, quoted or not.</summary>
    Identifier,

    /// <summary>A quoted, escaped, dollar-quoted, bit or hexadecimal string.</summary>
    StringLiteral,

    /// <summary>A number.</summary>
    NumericLiteral,

    /// <summary>A positional parameter such as <c>$1</c>.</summary>
    Parameter,

    /// <summary>An operator, including <c>::</c>, <c>:=</c> and <c>=&gt;</c>.</summary>
    Operator,

    /// <summary>Parentheses, brackets, comma, semicolon, dot, colon, and any other single character.</summary>
    Punctuation,

    /// <summary>A line or block comment.</summary>
    Comment,
}

/// <summary>Where PostgreSQL accepts a keyword as a name.</summary>
public enum SqlKeywordCategory
{
    /// <summary>The token is not a keyword.</summary>
    None,

    /// <summary>Usable as any name.</summary>
    Unreserved,

    /// <summary>Usable as a column or table name, not as a function or type name.</summary>
    ColumnName,

    /// <summary>Usable as a function or type name, not as a column or table name.</summary>
    TypeOrFunctionName,

    /// <summary>Never usable as a name without quotes.</summary>
    Reserved,
}

/// <summary>A token and where it is.</summary>
public readonly record struct SqlToken(TextSpan Span, SqlTokenKind Kind, SqlKeywordCategory KeywordCategory);
