using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Extensions;

namespace PGDT.Elements.Types;

/// <summary>
/// What exists for one element that is resolved: the types of the project, then what the catalogs know. It asks the
/// <see cref="SymbolTable"/>, which remembers the questions, so an element is only resolved again when an answer changes.
/// </summary>
/// <param name="element">The element, or the part of one.</param>
/// <param name="context">What the resolution gives.</param>
internal sealed class ProjectCatalog(ElementBuilder element, ResolutionContext context) : ICatalog
{
    private const int MaximumDepth = 100;

    private readonly ICatalog _catalog = context.Services.Get<ICatalog>();
    private int _depth;

    /// <summary>The element that defines a type: itself, the range of a multirange, the table of a row, the element of an array.</summary>
    /// <param name="type">The name in <c>pg_type</c>.</param>
    public Element? FindOwner(QualifiedName type) => FindElement(type) ?? (ElementNameOf(type) is { } element ? FindElement(element) : null);

    /// <summary>
    /// Says that the element uses what was found: the extension that brings it must be there before. An extension that
    /// nobody described counts when the name can come from it.
    /// </summary>
    public void Use<T>(CatalogAnswer<T> answer)
    {
        foreach (var extension in answer.Extensions.Select(ExtensionKind.IdOf).Where(id => context.Symbols.Find(id) is not null))
        {
            context.AddDependency(element.Id, extension, location: element.Origin);
        }
    }

    /// <inheritdoc />
    public CatalogAnswer<CatalogType> FindTypes(QualifiedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return FindElement(name) is { } element ? new([Describe(element, name)], IsComplete: true)
            : ElementNameOf(name) is { } item && FindElement(item) is not null ? new([new() { Name = name, Kind = CatalogTypeKind.Array, Category = 'A', Element = item }], IsComplete: true)
            : _catalog.FindTypes(name);
    }

    /// <summary>The functions of the catalogs, and those that make a range from its bounds.</summary>
    public CatalogAnswer<CatalogRoutine> FindRoutines(QualifiedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var known = _catalog.FindRoutines(name);
        if (name.Parts.Length != 2 || context.Symbols.Find(RangeTypeKind.ConstructorScope, name).Select(context.Symbols.Find).FirstOrDefault(found => found is not null) is not { } range)
        {
            return known;
        }

        var returned = name.Equals(range.Id.Name) ? name : RangeTypeKind.MultirangeNameOf(range);
        if (Describe(range, returned).Element is not { } element)
        {
            return known;
        }

        var text = new QualifiedName(CatalogPack.SystemSchema, "text");
        ImmutableArray<ImmutableArray<CatalogArgument>> signatures = name.Equals(range.Id.Name)
            ? [[Argument(element), Argument(element)], [Argument(element), Argument(element), Argument(text)]]
            : [[], [Argument(element)], [new() { Type = ArrayOf(element), Mode = CatalogArgumentMode.Variadic }]];
        return known with
        {
            Items = [.. known.Items, .. signatures.Select(arguments => new CatalogRoutine { Name = name, Arguments = arguments, Returns = returned, Volatility = CatalogVolatility.Immutable })],
        };

        static CatalogArgument Argument(QualifiedName type) => new() { Type = type };
    }

    /// <inheritdoc />
    public CatalogAnswer<CatalogOperator> FindOperators(QualifiedName name) => _catalog.FindOperators(name);

    /// <inheritdoc />
    public CatalogAnswer<CatalogRelation> FindRelations(QualifiedName name) => _catalog.FindRelations(name);

    /// <inheritdoc />
    public CatalogAnswer<CatalogOperatorClass> FindOperatorClasses(QualifiedName name) => _catalog.FindOperatorClasses(name);

    /// <inheritdoc />
    public CatalogAnswer<CatalogOperatorClass> FindDefaultOperatorClass(string accessMethod, QualifiedName type) => _catalog.FindDefaultOperatorClass(accessMethod, type);

    /// <inheritdoc />
    public CatalogAnswer<CatalogCast> FindCasts(QualifiedName source, QualifiedName target) => _catalog.FindCasts(source, target);

    /// <inheritdoc />
    public bool? Contains(CatalogNameKind kind, QualifiedName name) => _catalog.Contains(kind, name);

    /// <summary>The name of the array type of another one.</summary>
    public static QualifiedName ArrayOf(QualifiedName element) => element.Qualifier!.Append("_" + element.Name);

    private Element? FindElement(QualifiedName name) => name is not { Parts.Length: 2 } || name.Parts[0] == CatalogPack.SystemSchema ? null
        : context.Symbols.Find(TypeNames.Scope, name).Select(context.Symbols.Find).FirstOrDefault(found => found is not null);

    private static QualifiedName? ElementNameOf(QualifiedName type) => type is { Parts.Length: 2, Name: ['_', _, ..] } ? type.Qualifier!.Append(type.Name[1..]) : null;

    private CatalogType Describe(Element element, QualifiedName name)
    {
        var type = new CatalogType { Name = name, Category = 'C', Kind = CatalogTypeKind.Composite, Array = ArrayOf(name) };
        switch (element.Id.Kind)
        {
            case EnumKind.KindId:
                return type with { Category = 'E', Kind = CatalogTypeKind.Enum };
            case RangeTypeKind.KindId:
                return name.Equals(element.Id.Name) ? type with { Category = 'R', Kind = CatalogTypeKind.Range, Element = Resolve(element.Get(RangeTypeKind.Subtype)!)?.Name }
                    : type with { Category = 'R', Kind = CatalogTypeKind.Multirange, Element = element.Id.Name };
            case DomainKind.KindId:
                var found = Resolve(element.Get(DomainKind.Type)!);
                return type with { Category = found?.Category ?? 'U', Kind = CatalogTypeKind.Domain, Base = found?.Name };
            default:
                return type;
        }
    }

    /// <summary>A type as another element writes it, which is not resolved yet.</summary>
    private CatalogType? Resolve(string written)
    {
        // Two domains can be on each other in a script. Something else reports it.
        if (_depth >= MaximumDepth || TypeNames.NameOf(written) is not { Name: { } name, IsArray: var isArray })
        {
            return null;
        }

        _depth++;
        try
        {
            var type = this.ResolveType(name, context.Options.SearchPath).Items.FirstOrDefault();
            return type is null || !isArray ? type : FindTypes(type.Array ?? ArrayOf(type.Name)).Items.FirstOrDefault() ?? type with { Name = ArrayOf(type.Name), Category = 'A', Kind = CatalogTypeKind.Array, Element = type.Name };
        }
        finally
        {
            _depth--;
        }
    }
}
