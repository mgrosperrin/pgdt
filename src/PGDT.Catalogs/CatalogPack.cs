using System.Collections.Frozen;
using System.Collections.Immutable;
using PGDT.Core.Modeling;

namespace PGDT.Catalogs;

/// <summary>Where a pack comes from.</summary>
public sealed record CatalogPackInfo
{
    /// <summary>The PostgreSQL major version.</summary>
    public required int PostgresVersion { get; init; }

    /// <summary>The exact version of the server that the pack was read from, such as <c>18.6</c>.</summary>
    public required string ServerVersion { get; init; }

    /// <summary>The name of the extension, or <see langword="null"/> for PostgreSQL itself.</summary>
    public string? Extension { get; init; }

    /// <summary>The version of the extension that the pack describes.</summary>
    public string? ExtensionVersion { get; init; }

    /// <summary>
    /// The versions that the server could install, sorted by character code. Another server can have others.
    /// </summary>
    public ImmutableArray<string> AvailableVersions { get; init => field = value.IsDefault ? [] : value; } = [];

    /// <summary>The only schema that the extension accepts, or <see langword="null"/> when the user chooses.</summary>
    public string? FixedSchema { get; init; }

    /// <summary>Whether <c>ALTER EXTENSION ... SET SCHEMA</c> works.</summary>
    public bool IsRelocatable { get; init; }

    /// <summary>The extensions that this one needs.</summary>
    public ImmutableArray<string> Requires { get; init => field = value.IsDefault ? [] : value; } = [];
}

/// <summary>
/// The objects of one PostgreSQL major version or of one extension. It knows all of them: an object that it does not
/// have does not come from there.
/// </summary>
public sealed class CatalogPack : ICatalog
{
    /// <summary>The schema of the objects of PostgreSQL itself.</summary>
    public const string SystemSchema = "pg_catalog";

    private readonly FrozenDictionary<QualifiedName, CatalogType> _types;
    private readonly ILookup<QualifiedName, CatalogRoutine> _routines;
    private readonly ILookup<QualifiedName, CatalogOperator> _operators;
    private readonly FrozenDictionary<QualifiedName, CatalogRelation> _relations;
    private readonly ILookup<QualifiedName, CatalogOperatorClass> _operatorClasses;
    private readonly ILookup<(string, QualifiedName), CatalogOperatorClass> _defaultOperatorClasses;
    private readonly FrozenDictionary<(QualifiedName, QualifiedName), CatalogCast> _casts;
    private readonly FrozenSet<(CatalogNameKind, QualifiedName)> _names;

    internal CatalogPack(CatalogPackContent content)
    {
        Content = content;
        _types = content.Types.ToFrozenDictionary(type => type.Name);
        _routines = content.Routines.ToLookup(routine => routine.Name);
        _operators = content.Operators.ToLookup(@operator => @operator.Name);
        _relations = content.Relations.ToFrozenDictionary(relation => relation.Name);
        _operatorClasses = content.OperatorClasses.ToLookup(operatorClass => operatorClass.Name);
        _defaultOperatorClasses = content.OperatorClasses.Where(operatorClass => operatorClass.IsDefault)
            .ToLookup(operatorClass => (operatorClass.AccessMethod, operatorClass.Type));
        _casts = content.Casts.ToFrozenDictionary(cast => (cast.Source, cast.Target));
        _names = content.Names
            .SelectMany(entry => entry.Value.Select(name => (entry.Key, Normalize(entry.Key, name))))
            .ToFrozenSet();
    }

    /// <summary>Where the pack comes from.</summary>
    public CatalogPackInfo Info => Content.Info;

    /// <summary>All the types, without the row types of the relations.</summary>
    public ImmutableArray<CatalogType> Types => Content.Types;

    /// <summary>All the functions, procedures and aggregates.</summary>
    public ImmutableArray<CatalogRoutine> Routines => Content.Routines;

    /// <summary>All the tables and views.</summary>
    public ImmutableArray<CatalogRelation> Relations => Content.Relations;

    /// <inheritdoc />
    public IEnumerable<CatalogPack> Packs => [this];

    /// <summary>The extension that the pack describes, unless every database has it.</summary>
    private ImmutableArray<string> Extensions => Info.Extension is { } extension and not CatalogPacks.DefaultExtension ? [extension] : [];

    internal CatalogPackContent Content { get; }

    /// <inheritdoc />
    public CatalogAnswer<CatalogType> FindTypes(QualifiedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return One(_types.GetValueOrDefault(name) ?? RowType(name));
    }

    /// <inheritdoc />
    public CatalogAnswer<CatalogRoutine> FindRoutines(QualifiedName name) => Several(_routines[name]);

    /// <inheritdoc />
    public CatalogAnswer<CatalogOperator> FindOperators(QualifiedName name) => Several(_operators[name]);

    /// <inheritdoc />
    public CatalogAnswer<CatalogRelation> FindRelations(QualifiedName name) => One(_relations.GetValueOrDefault(name));

    /// <inheritdoc />
    public CatalogAnswer<CatalogOperatorClass> FindOperatorClasses(QualifiedName name) => Several(_operatorClasses[name]);

    /// <inheritdoc />
    public CatalogAnswer<CatalogOperatorClass> FindDefaultOperatorClass(string accessMethod, QualifiedName type) =>
        Several(_defaultOperatorClasses[(accessMethod, type)]) with { IsComplete = false };

    /// <inheritdoc />
    public CatalogAnswer<CatalogCast> FindCasts(QualifiedName source, QualifiedName target) =>
        One(_casts.GetValueOrDefault((source, target))) with { IsComplete = false };

    /// <inheritdoc />
    public bool? Contains(CatalogNameKind kind, QualifiedName name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return _names.Contains((kind, Normalize(kind, name))) ? true
            : HasSchema(kind) && name.Parts.Length == 1 ? null
            : kind switch
            {
                // The schema of temporary objects, which a function names to put it last in its search path.
                CatalogNameKind.Schema when Info.Extension is null && name.Name == "pg_temp" => true,

                // Libraries and users add parameters with a prefix, such as "app.user".
                CatalogNameKind.Parameter => name.Parts.Length > 1 || name.Name.Contains('.', StringComparison.Ordinal) ? null : false,

                // Each server has its own, except for the names that PostgreSQL keeps for itself.
                CatalogNameKind.Role or CatalogNameKind.Tablespace => name.Name.StartsWith("pg_", StringComparison.Ordinal) ? false : null,

                // initdb adds the locales of the operating system and of ICU.
                CatalogNameKind.Collation when Info.Extension is null && name.Parts[0] == SystemSchema => null,
                _ => false,
            };
    }

    /// <summary>All the names of a kind, such as those of the configuration parameters.</summary>
    public IEnumerable<QualifiedName> NamesOf(CatalogNameKind kind) => Content.Names.GetValueOrDefault(kind, []);

    private CatalogAnswer<T> One<T>(T? item)
        where T : class => Several<T>(item is null ? [] : [item]);

    private CatalogAnswer<T> Several<T>(IEnumerable<T> items)
    {
        ImmutableArray<T> found = [.. items];
        return new(found, IsComplete: true) { Extensions = found.IsEmpty ? [] : Extensions };
    }

    /// <summary>The row types of relations, and their arrays, are not in the pack: they follow from the relations.</summary>
    private CatalogType? RowType(QualifiedName name)
    {
        if (name.Parts.Length != 2)
        {
            return null;
        }

        if (IsRowType(name))
        {
            return new() { Name = name, Kind = CatalogTypeKind.Composite, Category = 'C', Array = new(name.Parts[0], "_" + name.Name) };
        }

        return name.Name.Length > 1 && name.Name[0] == '_' && new QualifiedName(name.Parts[0], name.Name[1..]) is var element && IsRowType(element)
            ? new() { Name = name, Kind = CatalogTypeKind.Array, Category = 'A', Element = element }
            : null;

        // Sequences and indexes are relations without a type.
        bool IsRowType(QualifiedName relation) => _relations.TryGetValue(relation, out var found)
            && found.Kind is not (CatalogRelationKind.Sequence or CatalogRelationKind.Index);
    }

    /// <summary>Whether the names of a kind have a schema.</summary>
    internal static bool HasSchema(CatalogNameKind kind) =>
        kind is CatalogNameKind.Collation or CatalogNameKind.OperatorFamily or CatalogNameKind.TextSearchConfiguration
            or CatalogNameKind.TextSearchDictionary or CatalogNameKind.TextSearchParser or CatalogNameKind.TextSearchTemplate;

    private static QualifiedName Normalize(CatalogNameKind kind, QualifiedName name) =>
        kind == CatalogNameKind.Parameter ? new(name.Name.ToLowerInvariant())
        : HasSchema(kind) ? name
        : new(name.Name);
}

/// <summary>The content of a pack, as it is stored.</summary>
internal sealed record CatalogPackContent
{
    public required CatalogPackInfo Info { get; init; }

    public ImmutableArray<CatalogType> Types { get; init; } = [];

    public ImmutableArray<CatalogRoutine> Routines { get; init; } = [];

    public ImmutableArray<CatalogOperator> Operators { get; init; } = [];

    public ImmutableArray<CatalogCast> Casts { get; init; } = [];

    public ImmutableArray<CatalogRelation> Relations { get; init; } = [];

    public ImmutableArray<CatalogOperatorClass> OperatorClasses { get; init; } = [];

    /// <summary>Names with a schema when the kind has one.</summary>
    public ImmutableSortedDictionary<CatalogNameKind, ImmutableArray<QualifiedName>> Names { get; init; } =
        ImmutableSortedDictionary<CatalogNameKind, ImmutableArray<QualifiedName>>.Empty;
}
