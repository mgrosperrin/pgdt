using System.Collections.Immutable;

namespace PGDT.Elements.Indexes;

/// <summary>What an index method can do (<c>pg_indexam_has_property</c>). Those of PostgreSQL are the same in every version.</summary>
/// <param name="IsOrdered">Whether it accepts <c>ASC</c>, <c>DESC</c> and <c>NULLS</c>.</param>
/// <param name="CanBeUnique">Whether it accepts <c>UNIQUE</c>.</param>
/// <param name="HasSeveralKeys">Whether it accepts more than one key.</param>
/// <param name="CanExclude">Whether an exclusion constraint can use it.</param>
/// <param name="CanInclude">Whether it accepts <c>INCLUDE</c>.</param>
internal sealed record IndexMethod(bool IsOrdered, bool CanBeUnique, bool HasSeveralKeys, bool CanExclude, bool CanInclude)
{
    /// <summary>The method of an index that does not say it.</summary>
    public const string Default = "btree";

    private static readonly ImmutableDictionary<string, IndexMethod> Known = new Dictionary<string, IndexMethod>(StringComparer.Ordinal)
    {
        [Default] = new(IsOrdered: true, CanBeUnique: true, HasSeveralKeys: true, CanExclude: true, CanInclude: true),
        ["hash"] = new(IsOrdered: false, CanBeUnique: false, HasSeveralKeys: false, CanExclude: true, CanInclude: false),
        ["gist"] = new(IsOrdered: false, CanBeUnique: false, HasSeveralKeys: true, CanExclude: true, CanInclude: true),
        ["spgist"] = new(IsOrdered: false, CanBeUnique: false, HasSeveralKeys: false, CanExclude: true, CanInclude: true),
        ["gin"] = new(IsOrdered: false, CanBeUnique: false, HasSeveralKeys: true, CanExclude: false, CanInclude: false),
        ["brin"] = new(IsOrdered: false, CanBeUnique: false, HasSeveralKeys: true, CanExclude: false, CanInclude: false),
    }.ToImmutableDictionary(StringComparer.Ordinal);

    /// <summary>The method of a primary key or of a unique constraint.</summary>
    /// <param name="isWithoutOverlaps">Whether its last column says <c>WITHOUT OVERLAPS</c>.</param>
    public static string OfKey(bool isWithoutOverlaps) => isWithoutOverlaps ? "gist" : Default;

    /// <summary>A method of PostgreSQL, or <see langword="null"/> for one of an extension.</summary>
    public static IndexMethod? Find(string name) => Known.GetValueOrDefault(name);
}
