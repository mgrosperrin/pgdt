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
/// The query. <c>$1</c> is an array with the oids of the schemas to read. The first two columns are the address of the
/// object, as in <see cref="CatalogAddress"/>: rows about an object that belongs to an extension are left out. It sorts
/// nothing and qualifies every name with <c>pg_catalog</c>.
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
    /// <summary>A query whose SQL is an embedded file, next to the kind.</summary>
    /// <param name="kind">A type of the same folder.</param>
    /// <param name="fileName">Such as <c>tables.sql</c>.</param>
    /// <param name="readRow">Reads the current row.</param>
    /// <param name="minimumVersion">The first PostgreSQL major version it is for.</param>
    /// <param name="maximumVersion">The last one.</param>
    public static CatalogQuery FromFile(
        Type kind,
        string fileName,
        Action<DbDataReader, CatalogReadContext> readRow,
        int minimumVersion = ProjectOptions.MinimumPostgresVersion,
        int maximumVersion = ProjectOptions.MaximumPostgresVersion)
    {
        ArgumentNullException.ThrowIfNull(kind);
        using var stream = kind.Assembly.GetManifestResourceStream(kind, fileName)
            ?? throw new ArgumentException($"{fileName} is not embedded next to {kind.Name}.", nameof(fileName));
        using var reader = new StreamReader(stream);
        return new(reader.ReadToEnd(), readRow, minimumVersion, maximumVersion);
    }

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
    private readonly Dictionary<ElementBuilder, ElementBuilder> _parents = [];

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
        _parents[element] = parent;
        _elements[address] = element;
        return element;
    }

    /// <summary>Whether an element is another one, or a child of it at any depth.</summary>
    public bool IsPartOf(ElementBuilder part, ElementBuilder whole)
    {
        for (var current = part; current is not null; current = _parents.GetValueOrDefault(current))
        {
            if (ReferenceEquals(current, whole))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The element read at an address, or <see langword="null"/> when no kind reads that object.</summary>
    public ElementBuilder? Find(CatalogAddress address) => _elements.GetValueOrDefault(address);
}
