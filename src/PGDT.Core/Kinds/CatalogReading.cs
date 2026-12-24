using System.Collections.Immutable;
using System.Data.Common;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Core.Options;

namespace PGDT.Core.Kinds;

/// <summary>Reads elements from the system catalogs of a live database.</summary>
public interface ICatalogReader : IElementPart
{
    /// <summary>
    /// The queries, run in this order after those of <see cref="IElementKind.ParentKinds"/>, or of all kinds for a
    /// facet. Declared as data so that the caller can send them all in one round trip.
    /// </summary>
    ImmutableArray<CatalogQuery> Queries { get; }
}

/// <summary>A query on the system catalogs, and how to read its rows.</summary>
/// <param name="Sql">
/// The query, for all schemas. It sorts nothing and qualifies every name with <c>pg_catalog</c>.
/// </param>
/// <param name="ReadRow">Reads the current row.</param>
/// <param name="MinimumVersion">The first PostgreSQL major version it is for.</param>
/// <param name="MaximumVersion">The last one.</param>
public sealed record CatalogQuery(
    string Sql,
    Action<DbDataReader, CatalogReadContext> ReadRow,
    int MinimumVersion = ProjectOptions.MinimumPostgresVersion,
    int MaximumVersion = ProjectOptions.MaximumPostgresVersion)
{
    /// <summary>Whether to run it on a server.</summary>
    public bool AppliesTo(int postgresVersion) => postgresVersion >= MinimumVersion && postgresVersion <= MaximumVersion;
}

/// <summary>What PostgreSQL uses to identify an object, as in <c>pg_depend</c>.</summary>
/// <param name="ClassId">The oid of the catalog, such as <c>'pg_catalog.pg_class'::regclass</c>.</param>
/// <param name="ObjectId">The oid of the row.</param>
/// <param name="SubId">The number of a column, or 0.</param>
public readonly record struct CatalogAddress(uint ClassId, uint ObjectId, int SubId = 0);

/// <summary>Collects the elements read from a database. Not thread-safe.</summary>
public sealed class CatalogReadContext(int postgresVersion, ModelBuilder model, KindServices? services = null) : KindContext(services)
{
    private readonly Dictionary<CatalogAddress, ElementBuilder> _elements = [];

    /// <summary>The major version of the server.</summary>
    public int PostgresVersion { get; } = postgresVersion;

    /// <summary>Where to report what the Model cannot say, such as an index that PostgreSQL marks as invalid.</summary>
    public DiagnosticBag Diagnostics { get; } = new();

    /// <summary>The Model being read.</summary>
    public ModelBuilder Model { get; } = model;

    /// <summary>The top-level element with an id, known from now on by its address.</summary>
    public ElementBuilder Define(ElementId id, CatalogAddress address)
    {
        var element = Model.Element(id);
        _elements[address] = element;
        return element;
    }

    /// <summary>The child with an id, known from now on by its address.</summary>
    public ElementBuilder DefineChild(ElementBuilder parent, ElementId id, CatalogAddress address)
    {
        ArgumentNullException.ThrowIfNull(parent);
        var element = parent.Child(id);
        _elements[address] = element;
        return element;
    }

    /// <summary>The element read at an address, or <see langword="null"/> when no kind reads that object.</summary>
    public ElementBuilder? Find(CatalogAddress address) => _elements.GetValueOrDefault(address);
}
