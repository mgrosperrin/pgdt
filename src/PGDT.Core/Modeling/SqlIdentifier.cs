using System.Diagnostics.CodeAnalysis;
using System.Text;
using PGDT.Parsing;

namespace PGDT.Core.Modeling;

/// <summary>PostgreSQL's rules for a single identifier.</summary>
/// <remarks>
/// Everywhere in PGDT an identifier is held as the server stores it: folded, and without quotes. Text with quotes only
/// exists where SQL is read or written.
/// </remarks>
public static class SqlIdentifier
{
    /// <summary>
    /// The longest name, in UTF-8 bytes. PostgreSQL silently cuts longer ones, and two of them can become the same.
    /// </summary>
    public const int MaximumBytes = 63;

    /// <summary>Whether PostgreSQL would cut the name.</summary>
    public static bool IsTooLong(string name) => Encoding.UTF8.GetByteCount(name) > MaximumBytes;

    /// <summary>The name in quotes, for generated SQL: always valid, whatever the reserved words of the server.</summary>
    public static string Quote(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }

    /// <summary>
    /// The name with quotes only when its characters need them. Reserved words are left as they are: this is for
    /// people and for ids, not for SQL.
    /// </summary>
    public static string ToDisplay(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Length > 0 && !char.IsAsciiDigit(name[0]) && name[0] != '$' && name.All(IsPlain) ? name : Quote(name);

        static bool IsPlain(char character) =>
            char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character is '_' or '$'
            || (character > 0x7F && char.IsLetter(character));
    }

    /// <summary>Reads one identifier, quoted or not, that starts at a position; moves the position after it.</summary>
    internal static bool TryRead(string text, ref int position, [NotNullWhen(true)] out string? name)
    {
        var start = position;
        name = null;
        if (position < text.Length && text[position] == '"')
        {
            var value = new StringBuilder();
            for (position++; position < text.Length; position++)
            {
                if (text[position] != '"')
                {
                    value.Append(text[position]);
                }
                else if (position + 1 < text.Length && text[position + 1] == '"')
                {
                    value.Append('"');
                    position++;
                }
                else
                {
                    position++;
                    name = value.ToString();
                    return IsValid(name);
                }
            }

            return false;
        }

        while (position < text.Length && IsUnquoted(text[position], isFirst: position == start))
        {
            position++;
        }

        name = IdentifierRules.Fold(text[start..position]);
        return name.Length > 0;

        static bool IsUnquoted(char character, bool isFirst) =>
            char.IsAsciiLetter(character) || character is '_' or > '\x7F'
            || (!isFirst && (char.IsAsciiDigit(character) || character == '$'));
    }

    /// <summary>A name is never empty and never contains a NUL character.</summary>
    internal static bool IsValid(string name) => name.Length > 0 && !name.Contains('\0', StringComparison.Ordinal);
}
