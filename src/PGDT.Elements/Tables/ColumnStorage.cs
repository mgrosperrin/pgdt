using System.Collections.Frozen;
using PGDT.Catalogs;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Types;
using PgSqlParser;

namespace PGDT.Elements.Tables;

/// <summary>How PostgreSQL stores the values of a column that are long: <c>STORAGE</c> and <c>COMPRESSION</c>.</summary>
internal static class ColumnStorage
{
    /// <summary>What <c>STORAGE</c> can say, with the letter of <c>pg_attribute</c>.</summary>
    public const string Plain = "plain", External = "external", Main = "main", Extended = "extended";

    // The types of PostgreSQL whose values can be long. All the others have only one way.
    private static readonly FrozenSet<string> Long = FrozenSet.Create(StringComparer.Ordinal,
        "text", "varchar", "bpchar", "bytea", "json", "jsonb", "jsonpath", "xml", "path", "polygon", "bit", "varbit", "tsvector", "refcursor");

    private static readonly FrozenSet<string> Short = FrozenSet.Create(StringComparer.Ordinal, "inet", "cidr", "numeric");

    /// <summary>The meaning of a letter.</summary>
    public static string? Of(string letter) => letter switch { "p" => Plain, "e" => External, "m" => Main, "x" => Extended, _ => null };

    /// <summary>What a type has unless told otherwise, or <see langword="null"/> when nobody knows here.</summary>
    /// <param name="type">The type of the column.</param>
    /// <param name="model">The Model with the types of the project.</param>
    public static string? UsualOf(string type, Model model)
    {
        if (SqlTree.ParseNode($"NULL::{TypeNames.BaseOf(type, model)}") is not TypeCast { TypeName: { } parsed })
        {
            return null;
        }

        if (parsed.ArrayBounds.Count > 0)
        {
            return Extended;
        }

        var name = new QualifiedName([.. parsed.Names.Select(part => part.String.Sval)]);
        if (name.Parts.Length > 1 && name.Parts[0] != CatalogPack.SystemSchema)
        {
            return model.Elements.Where(element => element.Id.Name.Equals(name)).Select(element => element.Id.Kind switch
            {
                EnumKind.KindId => Plain,
                CompositeTypeKind.KindId or RangeTypeKind.KindId or TableKind.KindId => Extended,
                _ => null,
            }).OfType<string>().FirstOrDefault();
        }

        return Long.Contains(name.Name) || name.Name.EndsWith("range", StringComparison.Ordinal) ? Extended : Short.Contains(name.Name) ? Main : Plain;
    }

    /// <summary>Compares two values of <see cref="ColumnKind.Storage"/>: a database does not say the usual one, and a script can.</summary>
    public static ComparisonResult? Compare(Element source, Element target, ComparisonContext context)
    {
        var (wanted, current) = (source.Get(ColumnKind.Storage), target.Get(ColumnKind.Storage));
        if (wanted == current || (wanted is not null && current is not null))
        {
            return null;
        }

        var usual = wanted is null ? UsualOf(target.Get(ColumnKind.Type)!, context.Target) : UsualOf(source.Get(ColumnKind.Type)!, context.Source);
        return usual is null ? wanted is null ? ComparisonResult.Different : ComparisonResult.Unverifiable
            : usual == (wanted ?? current) ? ComparisonResult.Equal
            : ComparisonResult.Different;
    }
}
