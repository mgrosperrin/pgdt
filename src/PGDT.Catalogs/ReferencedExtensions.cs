using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Options;

namespace PGDT.Catalogs;

/// <summary>An extension that a project can create, because it references its pack.</summary>
public sealed class ReferencedExtension
{
    private readonly Func<string?, IReadOnlyDictionary<string, string>?, CatalogPack> _load;

    private ReferencedExtension(Func<string?, IReadOnlyDictionary<string, string>?, CatalogPack> load)
    {
        _load = load;
        Info = load(null, null).Info;
    }

    /// <summary>Where the pack comes from.</summary>
    public CatalogPackInfo Info { get; }

    /// <summary>The name of the extension.</summary>
    public string Name => Info.Extension!;

    /// <summary>An extension of which PGDT has the pack.</summary>
    /// <returns><see langword="null"/> when there is none.</returns>
    public static ReferencedExtension? BuiltIn(int postgresVersion, string name) =>
        CatalogPacks.Extensions(postgresVersion).Contains(name)
            ? new((schema, required) => CatalogPacks.Extension(postgresVersion, name, schema, required)!)
            : null;

    /// <summary>An extension of which the user has the pack.</summary>
    /// <param name="pack">The content of the file.</param>
    /// <exception cref="JsonException">It is not the pack of an extension.</exception>
    public static ReferencedExtension Read(byte[] pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        try
        {
            var extension = new ReferencedExtension((schema, required) => CatalogPackFormat.Read(new MemoryStream(pack), schema, required));
            return extension.Info.Extension is null ? throw new JsonException("The pack does not describe an extension.") : extension;
        }
        catch (ArgumentException exception)
        {
            throw new JsonException("The pack describes an object twice.", exception);
        }
    }

    /// <summary>The objects of the extension.</summary>
    /// <param name="schema">Where it is installed.</param>
    /// <param name="requiredSchemas">Where the extensions it needs are.</param>
    public CatalogPack Load(string schema, IReadOnlyDictionary<string, string> requiredSchemas) => _load(schema, requiredSchemas);
}

/// <summary>The extensions that a project can create. Immutable; a service of every phase of a compilation.</summary>
public sealed class ReferencedExtensions
{
    private readonly FrozenDictionary<string, ReferencedExtension> _extensions;

    /// <summary>Creates the set. The one that every database has is always in it.</summary>
    /// <param name="postgresVersion">The PostgreSQL major version of the project.</param>
    /// <param name="extensions">Those that the project references; the last one with a name wins.</param>
    public ReferencedExtensions(int postgresVersion, IEnumerable<ReferencedExtension> extensions) =>
        _extensions = extensions.Prepend(ReferencedExtension.BuiltIn(postgresVersion, CatalogPacks.DefaultExtension)!)
            .GroupBy(extension => extension.Name, StringComparer.Ordinal)
            .ToFrozenDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);

    /// <summary>The extension with a name, or <see langword="null"/> when the project does not reference it.</summary>
    public ReferencedExtension? Find(string name) => _extensions.GetValueOrDefault(name);
}

/// <summary>
/// For a kind whose elements bring objects that no script defines, as an extension does. The compiler asks before it
/// looks any name up, and adds the answer to the <see cref="ICatalog"/> that it gives to all kinds.
/// </summary>
public interface ICatalogSource : IElementKind
{
    /// <summary>What the elements of this kind bring.</summary>
    /// <param name="elements">All of them, as bound: their names are not resolved yet.</param>
    /// <param name="options">The settings of the project.</param>
    /// <param name="services">With the <see cref="ICatalog"/> of a new database.</param>
    IEnumerable<ICatalog> GetCatalogs(ImmutableArray<Element> elements, ProjectOptions options, KindServices services);
}
