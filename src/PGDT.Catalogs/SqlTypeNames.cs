using System.Collections.Frozen;
using PGDT.Core.Modeling;

namespace PGDT.Catalogs;

/// <summary>The names that the SQL standard gives to some types of PostgreSQL, and those that are not types.</summary>
public static class SqlTypeNames
{
    // From format_type in the PostgreSQL sources. "char" with quotes is another type than char, and any is a key word.
    private static readonly FrozenDictionary<string, string> SqlNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["any"] = "\"any\"",
        ["bit"] = "bit",
        ["bool"] = "boolean",
        ["bpchar"] = "character",
        ["char"] = "\"char\"",
        ["float4"] = "real",
        ["float8"] = "double precision",
        ["int2"] = "smallint",
        ["int4"] = "integer",
        ["int8"] = "bigint",
        ["interval"] = "interval",
        ["numeric"] = "numeric",
        ["time"] = "time without time zone",
        ["timestamp"] = "timestamp without time zone",
        ["timestamptz"] = "timestamp with time zone",
        ["timetz"] = "time with time zone",
        ["varbit"] = "bit varying",
        ["varchar"] = "character varying",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["char"] = "bpchar",
        ["char varying"] = "varchar",
        ["dec"] = "numeric",
        ["decimal"] = "numeric",
        ["float"] = "float8",
        ["int"] = "int4",
        ["national char"] = "bpchar",
        ["national char varying"] = "varchar",
        ["national character"] = "bpchar",
        ["national character varying"] = "varchar",
        ["nchar"] = "bpchar",
        ["nchar varying"] = "varchar",
        ["time"] = "time",
        ["timestamp"] = "timestamp",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> Serials = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["bigserial"] = "int8",
        ["serial"] = "int4",
        ["serial2"] = "int2",
        ["serial4"] = "int4",
        ["serial8"] = "int8",
        ["smallserial"] = "int2",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> CatalogNames = SqlNames
        .Where(name => name.Key is not ("char" or "any"))
        .Select(name => KeyValuePair.Create(name.Value, name.Key))
        .Concat(Aliases.Where(alias => !SqlNames.Values.Contains(alias.Key)))
        .ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// The type of <c>pg_catalog</c> that a name of the SQL standard means: <c>integer</c> is <c>int4</c>. The parser
    /// already replaces such names in a script; use this for text that did not go through it.
    /// </summary>
    /// <returns><see langword="null"/> for any other name.</returns>
    public static QualifiedName? FromSql(string name) =>
        CatalogNames.TryGetValue(name, out var catalogName) ? new(CatalogPack.SystemSchema, catalogName) : null;

    /// <summary>The name for people, as <c>format_type</c> writes it: <c>integer</c>, <c>text</c>, <c>app.status</c>.</summary>
    public static string ToDisplay(QualifiedName type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Parts.Length == 2 && type.Parts[0] == CatalogPack.SystemSchema
            ? SqlNames.GetValueOrDefault(type.Name) ?? SqlIdentifier.ToDisplay(type.Name)
            : type.ToString();
    }

    /// <summary>
    /// The type of a column declared <c>serial</c> or the like, which are not types: they bring a sequence and a default.
    /// </summary>
    /// <returns><see langword="null"/> for any other name.</returns>
    public static QualifiedName? SerialBaseType(string name) =>
        Serials.TryGetValue(name, out var type) ? new(CatalogPack.SystemSchema, type) : null;
}
