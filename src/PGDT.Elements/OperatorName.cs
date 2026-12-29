using PGDT.Catalogs;
using PGDT.Core.Modeling;

namespace PGDT.Elements;

/// <summary>The name of an operator in a property: <c>app.=</c>, without a schema when PostgreSQL has it.</summary>
internal static class OperatorName
{
    /// <summary>The text for a name.</summary>
    public static string ToText(QualifiedName name) => name.Qualifier is { } schema && schema.Name != CatalogPack.SystemSchema ? $"{schema}.{name.Name}" : name.Name;

    /// <summary>The name in a text.</summary>
    public static QualifiedName Parse(string text) => text.LastIndexOf('.') is > 0 and var dot ? QualifiedName.Parse(text[..dot]).Append(text[(dot + 1)..]) : new(text);

    /// <summary>The operator in a statement.</summary>
    public static string ToSql(string text) => Parse(text) is { Qualifier: { } schema } name ? $"OPERATOR({schema.ToSql()}.{name.Name})" : text;
}
