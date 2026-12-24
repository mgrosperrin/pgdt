using PGDT.Core.Kinds;
using PGDT.Core.Modeling;

namespace PGDT.Comparison.Normalization;

/// <summary>Compares the names of types: <c>varchar(10)</c> is <c>character varying(10)</c>, and <c>int4[]</c> is <c>integer[]</c>.</summary>
public sealed class TypeNameNormalizer : IPropertyNormalizer
{
    /// <inheritdoc />
    public PropertyComparison Comparison => PropertyComparison.TypeName;

    /// <inheritdoc />
    public string Normalize(PropertyValue value) => Normalize(value?.ToString() ?? "");

    /// <inheritdoc />
    public ComparisonResult Compare(PropertyValue source, PropertyValue target) =>
        Normalize(source) == Normalize(target) ? ComparisonResult.Equal : ComparisonResult.Different;

    /// <summary>The name as PostgreSQL writes it, or as it is when it is not one.</summary>
    public static string Normalize(string type) =>
        SqlTree.Parse($"NULL::{type}") is { Label: SqlTree.Cast } cast ? cast.Children[1].Value! : type;
}
