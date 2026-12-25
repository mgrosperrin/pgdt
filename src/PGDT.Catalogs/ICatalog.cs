using System.Collections.Immutable;
using PGDT.Core.Modeling;

namespace PGDT.Catalogs;

/// <summary>What a catalog knows about a name.</summary>
/// <param name="Items">What has the name; several for overloads.</param>
/// <param name="IsComplete">
/// Whether nothing else can have the name. When it is <see langword="false"/>, never report the name as wrong.
/// </param>
public sealed record CatalogAnswer<T>(ImmutableArray<T> Items, bool IsComplete)
{
    /// <summary>
    /// The extensions that bring the items. When there are none, those that nobody described: the name can come from
    /// one of them.
    /// </summary>
    public ImmutableArray<string> Extensions { get; init; } = [];

    /// <summary>Whether the name certainly means nothing.</summary>
    public bool IsAbsent => Items.IsEmpty && IsComplete;

    /// <summary>Whether something has the name.</summary>
    public bool IsFound => !Items.IsEmpty;

    /// <summary>Both answers together.</summary>
    internal CatalogAnswer<T> Add(CatalogAnswer<T> other) => new(
        Items.IsEmpty ? other.Items : other.Items.IsEmpty ? Items : [.. Items, .. other.Items], IsComplete && other.IsComplete)
    {
        Extensions = IsFound != other.IsFound ? (IsFound ? this : other).Extensions
            : other.Extensions.IsEmpty ? Extensions
            : [.. Extensions.Union(other.Extensions, StringComparer.Ordinal)],
    };
}

/// <summary>Kinds of objects of which a catalog only knows the names.</summary>
public enum CatalogNameKind
{
    /// <summary>A schema.</summary>
    Schema,

    /// <summary>A collation; its name has a schema.</summary>
    Collation,

    /// <summary>An operator family; its name has a schema.</summary>
    OperatorFamily,

    /// <summary>A method for indexes, such as <c>btree</c>.</summary>
    IndexAccessMethod,

    /// <summary>A method for tables, such as <c>heap</c>.</summary>
    TableAccessMethod,

    /// <summary>A procedural language.</summary>
    Language,

    /// <summary>A role that every server has, such as <c>pg_monitor</c>.</summary>
    Role,

    /// <summary>A tablespace.</summary>
    Tablespace,

    /// <summary>A configuration parameter; its case does not matter.</summary>
    Parameter,

    /// <summary>A text search configuration; its name has a schema.</summary>
    TextSearchConfiguration,

    /// <summary>A text search dictionary; its name has a schema.</summary>
    TextSearchDictionary,

    /// <summary>A text search parser; its name has a schema.</summary>
    TextSearchParser,

    /// <summary>A text search template; its name has a schema.</summary>
    TextSearchTemplate,

    /// <summary>A foreign data wrapper.</summary>
    ForeignDataWrapper,
}

/// <summary>
/// Knows what exists. Names are complete, with their schema: <see cref="CatalogResolution"/> adds the search path.
/// Implementations are immutable and safe to call from several threads.
/// </summary>
public interface ICatalog
{
    /// <summary>A type. A relation is also the type of its rows.</summary>
    CatalogAnswer<CatalogType> FindTypes(QualifiedName name);

    /// <summary>Functions, procedures and aggregates.</summary>
    CatalogAnswer<CatalogRoutine> FindRoutines(QualifiedName name);

    /// <summary>Operators, such as <c>pg_catalog.||</c>.</summary>
    CatalogAnswer<CatalogOperator> FindOperators(QualifiedName name);

    /// <summary>A table, a view, or anything that shares their set of names (<see cref="CatalogRelationKind"/>).</summary>
    CatalogAnswer<CatalogRelation> FindRelations(QualifiedName name);

    /// <summary>An operator class; one per index method.</summary>
    CatalogAnswer<CatalogOperatorClass> FindOperatorClasses(QualifiedName name);

    /// <summary>
    /// The operator class that an index on a type uses unless told otherwise. Never certainly absent: the type can use
    /// the class of another one, as <c>varchar</c> does with <c>text</c>, and any array the one of <c>anyarray</c>.
    /// </summary>
    CatalogAnswer<CatalogOperatorClass> FindDefaultOperatorClass(string accessMethod, QualifiedName type);

    /// <summary>
    /// The cast that <c>pg_cast</c> has from a type to another one. Never certainly absent: PostgreSQL also converts
    /// through text, from item to item in arrays, and between a domain and its type.
    /// </summary>
    CatalogAnswer<CatalogCast> FindCasts(QualifiedName source, QualifiedName target);

    /// <summary>
    /// Whether an object exists. For a kind whose names have a schema, give it: <see cref="CatalogResolution.ResolveName"/>
    /// looks in the search path.
    /// </summary>
    /// <returns><see langword="null"/> when nobody can tell.</returns>
    bool? Contains(CatalogNameKind kind, QualifiedName name);

    /// <summary>The packs that the answers come from, to list what exists. An extension without a pack is not there.</summary>
    IEnumerable<CatalogPack> Packs => [];
}
