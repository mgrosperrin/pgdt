namespace PGDT.Templates;

/// <summary>Names in SQL. The extension of Visual Studio compiles this file too.</summary>
internal static class SqlIdentifier
{
    /// <summary>The words that cannot be the name of a schema or of an extension without quotes, in any version.</summary>
    internal const string ReservedWords = """
        all analyse analyze and any array as asc asymmetric authorization binary both case cast check collate
        collation column concurrently constraint create cross current_catalog current_date current_role current_schema
        current_time current_timestamp current_user default deferrable desc distinct do else end except false fetch
        for foreign freeze from full grant group having ilike in initially inner intersect into is isnull join lateral
        leading left like limit localtime localtimestamp natural not notnull null offset on only or order outer
        overlaps placing primary references returning right select session_user similar some symmetric system_user
        table tablesample then to trailing true union unique user using variadic verbose when where window with
        """;

    /// <summary>Quotes a name that PostgreSQL would otherwise not read, or read in lower case.</summary>
    /// <param name="name">The name that a person wrote.</param>
    internal static string Quote(string name)
    {
        var plain = name.Length > 0 && !(name[0] is >= '0' and <= '9');
        foreach (var letter in name)
        {
            plain &= letter is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_';
        }

        return plain && System.Array.IndexOf(ReservedWords.Split((char[]?)null, System.StringSplitOptions.RemoveEmptyEntries), name) < 0
            ? name
            : "\"" + name.Replace("\"", "\"\"") + "\"";
    }
}
