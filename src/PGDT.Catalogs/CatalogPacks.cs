using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;

namespace PGDT.Catalogs;

/// <summary>The packs that come with PGDT.</summary>
public static class CatalogPacks
{
    /// <summary>The extension that every database has unless someone removed it.</summary>
    public const string DefaultExtension = "plpgsql";

    private const string ServerPack = "postgresql";

    private static readonly ConcurrentDictionary<int, Lazy<CatalogPack>> Servers = new();
    private static readonly ConcurrentDictionary<int, Lazy<ICatalog>> NewDatabases = new();

    // Resources are called packs/18/pg_trgm, with the separator of the machine that built the assembly.
    private static readonly FrozenDictionary<(int Version, string Name), string> Resources = typeof(CatalogPacks).Assembly.GetManifestResourceNames()
        .Select(resource => (Resource: resource, Parts: resource.Split('/', '\\')))
        .Where(item => item.Parts is ["packs", _, _])
        .ToFrozenDictionary(item => (int.Parse(item.Parts[1], CultureInfo.InvariantCulture), item.Parts[2]), item => item.Resource);

    /// <summary>The PostgreSQL major versions.</summary>
    public static ImmutableArray<int> Versions { get; } = [.. Resources.Keys.Select(key => key.Version).Distinct().Order()];

    /// <summary>The extensions that are known for a PostgreSQL major version, sorted.</summary>
    public static ImmutableArray<string> Extensions(int postgresVersion) =>
    [
        .. Resources.Keys.Where(key => key.Version == postgresVersion && key.Name != ServerPack)
            .Select(key => key.Name).Order(StringComparer.Ordinal),
    ];

    /// <summary>PostgreSQL itself. Loaded once.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The version is not one of <see cref="Versions"/>.</exception>
    public static CatalogPack PostgreSql(int postgresVersion) => Servers.GetOrAdd(
        postgresVersion, version => new(() => Load(version, ServerPack, null, null)
            ?? throw new ArgumentOutOfRangeException(nameof(postgresVersion), version, "There is no pack for this version."))).Value;

    /// <summary>What a new database has: PostgreSQL and the extension <c>plpgsql</c>. Loaded once.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The version is not one of <see cref="Versions"/>.</exception>
    public static ICatalog NewDatabase(int postgresVersion) => NewDatabases.GetOrAdd(
        postgresVersion, version => new(() => new CompositeCatalog(PostgreSql(version), Extension(version, DefaultExtension)!))).Value;

    /// <summary>An extension. Loaded at each call: keep the result.</summary>
    /// <param name="postgresVersion">The PostgreSQL major version.</param>
    /// <param name="name">The name of the extension.</param>
    /// <param name="schema">Where the project installs it.</param>
    /// <param name="requiredSchemas">Where the extensions it needs are, when that is somewhere else.</param>
    /// <returns><see langword="null"/> when no pack describes it: combine <see cref="UnknownCatalog"/> instead.</returns>
    public static CatalogPack? Extension(
        int postgresVersion, string name, string? schema = null, IReadOnlyDictionary<string, string>? requiredSchemas = null) =>
        name == ServerPack ? null : Load(postgresVersion, name, schema, requiredSchemas);

    private static CatalogPack? Load(int postgresVersion, string name, string? schema, IReadOnlyDictionary<string, string>? requiredSchemas)
    {
        using var stream = Open(postgresVersion, name);
        return stream is null ? null : CatalogPackFormat.Read(stream, schema, requiredSchemas);
    }

    internal static Stream? Open(int postgresVersion, string name) => Resources.TryGetValue((postgresVersion, name), out var resource)
        ? typeof(CatalogPacks).Assembly.GetManifestResourceStream(resource)
        : null;
}
