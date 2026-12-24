namespace PGDT.Parsing;

/// <summary>What PostgreSQL does with the identifiers it reads.</summary>
public static class IdentifierRules
{
    /// <summary>
    /// Folds an unquoted identifier. Only the letters A to Z change, as in a UTF-8 database: <c>É</c> stays as it is.
    /// </summary>
    public static string Fold(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return string.Create(name.Length, name, static (folded, source) =>
        {
            for (var index = 0; index < source.Length; index++)
            {
                folded[index] = char.IsAsciiLetterUpper(source[index]) ? (char)(source[index] | 0x20) : source[index];
            }
        });
    }
}
