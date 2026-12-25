using System.Collections.Immutable;
using PGDT.Core.Modeling;

namespace PGDT.Catalogs;

/// <summary>
/// Several catalogs together: PostgreSQL, extensions, the project itself. A name is certainly absent only when all of
/// them say so.
/// </summary>
public sealed class CompositeCatalog(params ImmutableArray<ICatalog> catalogs) : ICatalog
{
    /// <inheritdoc />
    public CatalogAnswer<CatalogType> FindTypes(QualifiedName name) => Find(catalog => catalog.FindTypes(name));

    /// <inheritdoc />
    public CatalogAnswer<CatalogRoutine> FindRoutines(QualifiedName name) => Find(catalog => catalog.FindRoutines(name));

    /// <inheritdoc />
    public CatalogAnswer<CatalogOperator> FindOperators(QualifiedName name) => Find(catalog => catalog.FindOperators(name));

    /// <inheritdoc />
    public CatalogAnswer<CatalogRelation> FindRelations(QualifiedName name) => Find(catalog => catalog.FindRelations(name));

    /// <inheritdoc />
    public CatalogAnswer<CatalogOperatorClass> FindOperatorClasses(QualifiedName name) => Find(catalog => catalog.FindOperatorClasses(name));

    /// <inheritdoc />
    public CatalogAnswer<CatalogOperatorClass> FindDefaultOperatorClass(string accessMethod, QualifiedName type) =>
        Find(catalog => catalog.FindDefaultOperatorClass(accessMethod, type));

    /// <inheritdoc />
    public CatalogAnswer<CatalogCast> FindCasts(QualifiedName source, QualifiedName target) => Find(catalog => catalog.FindCasts(source, target));

    /// <inheritdoc />
    public IEnumerable<CatalogPack> Packs => catalogs.SelectMany(catalog => catalog.Packs);

    /// <inheritdoc />
    public bool? Contains(CatalogNameKind kind, QualifiedName name)
    {
        bool? result = false;
        foreach (var catalog in catalogs)
        {
            switch (catalog.Contains(kind, name))
            {
                case true:
                    return true;
                case null:
                    result = null;
                    break;
            }
        }

        return result;
    }

    private CatalogAnswer<T> Find<T>(Func<ICatalog, CatalogAnswer<T>> find) =>
        catalogs.Aggregate(new CatalogAnswer<T>([], IsComplete: true), (answer, catalog) => answer.Add(find(catalog)));
}

/// <summary>
/// Stands for something that nobody described, such as an extension without a pack: any name may come from there, so no
/// name is certainly absent.
/// </summary>
public sealed class UnknownCatalog : ICatalog
{
    private readonly ImmutableArray<string> _extensions;

    private UnknownCatalog(ImmutableArray<string> extensions) => _extensions = extensions;

    /// <summary>For something that has no name.</summary>
    public static UnknownCatalog Instance { get; } = new([]);

    /// <summary>For an extension without a pack.</summary>
    public static UnknownCatalog ForExtension(string name) => new([name]);

    /// <inheritdoc />
    public CatalogAnswer<CatalogType> FindTypes(QualifiedName name) => Unknown<CatalogType>();

    /// <inheritdoc />
    public CatalogAnswer<CatalogRoutine> FindRoutines(QualifiedName name) => Unknown<CatalogRoutine>();

    /// <inheritdoc />
    public CatalogAnswer<CatalogOperator> FindOperators(QualifiedName name) => Unknown<CatalogOperator>();

    /// <inheritdoc />
    public CatalogAnswer<CatalogRelation> FindRelations(QualifiedName name) => Unknown<CatalogRelation>();

    /// <inheritdoc />
    public CatalogAnswer<CatalogOperatorClass> FindOperatorClasses(QualifiedName name) => Unknown<CatalogOperatorClass>();

    /// <inheritdoc />
    public CatalogAnswer<CatalogOperatorClass> FindDefaultOperatorClass(string accessMethod, QualifiedName type) => Unknown<CatalogOperatorClass>();

    /// <inheritdoc />
    public CatalogAnswer<CatalogCast> FindCasts(QualifiedName source, QualifiedName target) => Unknown<CatalogCast>();

    /// <inheritdoc />
    public bool? Contains(CatalogNameKind kind, QualifiedName name) => null;

    private CatalogAnswer<T> Unknown<T>() => new([], IsComplete: false) { Extensions = _extensions };
}
