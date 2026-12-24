using System.Collections.Immutable;
using PGDT.Core.Modeling;

namespace PGDT.Catalogs;

/// <summary>Finds what a name in a script means, with the search path.</summary>
/// <remarks>
/// <c>pg_catalog</c> comes first unless the path has it somewhere else. A name with a schema is only looked for there.
/// </remarks>
public static class CatalogResolution
{
    /// <summary>The type that a name means: the first one on the path.</summary>
    public static CatalogAnswer<CatalogType> ResolveType(this ICatalog catalog, QualifiedName name, IEnumerable<string> searchPath) =>
        First(name, searchPath, catalog.FindTypes);

    /// <summary>The table or view that a name means: the first one on the path.</summary>
    public static CatalogAnswer<CatalogRelation> ResolveRelation(this ICatalog catalog, QualifiedName name, IEnumerable<string> searchPath) =>
        First(name, searchPath, catalog.FindRelations);

    /// <summary>
    /// The routines that a call can mean, from every schema of the path: the types of the arguments then choose.
    /// Never certainly absent when the call can also be a conversion to the type of that name.
    /// </summary>
    /// <param name="catalog">The catalog.</param>
    /// <param name="name">The name as written.</param>
    /// <param name="searchPath">The search path.</param>
    /// <param name="argumentCount">The number of arguments of the call, or <see langword="null"/> for all overloads.</param>
    public static CatalogAnswer<CatalogRoutine> ResolveRoutines(
        this ICatalog catalog, QualifiedName name, IEnumerable<string> searchPath, int? argumentCount = null)
    {
        var all = All(name, searchPath, catalog.FindRoutines);

        // int4('1') and app.my_domain(1) are conversions, written as calls.
        if (argumentCount is null or 1 && !catalog.ResolveType(name, searchPath).IsAbsent)
        {
            all = all with { IsComplete = false };
        }

        return argumentCount is null
            ? all
            : all with { Items = [.. all.Items.Where(routine => routine.AcceptsArgumentCount(argumentCount.Value))] };
    }

    /// <summary>
    /// What a name means for a kind of which only the names are known, such as a collation: with its schema, the first
    /// one on the path. A kind whose names have no schema does not use the path.
    /// </summary>
    public static CatalogAnswer<QualifiedName> ResolveName(
        this ICatalog catalog, CatalogNameKind kind, QualifiedName name, IEnumerable<string> searchPath)
    {
        return CatalogPack.HasSchema(kind) ? First(name, searchPath, Find) : Find(name);

        CatalogAnswer<QualifiedName> Find(QualifiedName candidate) => catalog.Contains(kind, candidate) switch
        {
            true => new([candidate], IsComplete: true),
            false => new([], IsComplete: true),
            null => new([], IsComplete: false),
        };
    }

    /// <summary>The operators that a name can mean, from every schema of the path.</summary>
    public static CatalogAnswer<CatalogOperator> ResolveOperators(this ICatalog catalog, QualifiedName name, IEnumerable<string> searchPath) =>
        All(name, searchPath, catalog.FindOperators);

    private static CatalogAnswer<T> First<T>(QualifiedName name, IEnumerable<string> searchPath, Func<QualifiedName, CatalogAnswer<T>> find)
    {
        var isComplete = true;
        foreach (var candidate in Candidates(name, searchPath))
        {
            var answer = find(candidate);
            isComplete &= answer.IsComplete;
            if (answer.IsFound)
            {
                return answer with { IsComplete = isComplete };
            }
        }

        return new([], isComplete);
    }

    private static CatalogAnswer<T> All<T>(QualifiedName name, IEnumerable<string> searchPath, Func<QualifiedName, CatalogAnswer<T>> find) =>
        Candidates(name, searchPath).Aggregate(
            new CatalogAnswer<T>([], IsComplete: true), (answer, candidate) => answer.Add(find(candidate)));

    private static ImmutableArray<QualifiedName> Candidates(QualifiedName name, IEnumerable<string> searchPath)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Parts.Length > 1)
        {
            return [name];
        }

        var schemas = searchPath.Distinct(StringComparer.Ordinal).ToList();
        if (!schemas.Contains(CatalogPack.SystemSchema))
        {
            schemas.Insert(0, CatalogPack.SystemSchema);
        }

        return [.. schemas.Select(schema => new QualifiedName(schema, name.Name))];
    }
}
