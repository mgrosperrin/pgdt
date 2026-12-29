using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using PGDT.Catalogs;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Aggregates;
using PGDT.Elements.Collations;
using PGDT.Elements.Extensions;
using PGDT.Elements.Routines;

namespace PGDT.Elements.Types;

/// <summary>
/// What exists for one element that is resolved: the types of the project, then what the catalogs know. It asks the
/// <see cref="SymbolTable"/>, which remembers the questions, so an element is only resolved again when an answer changes.
/// </summary>
/// <param name="catalog">What PostgreSQL and the extensions have.</param>
/// <param name="find">What a complete name means in a set of names of the project, or of a Model.</param>
/// <param name="searchPath">The search path of the scripts.</param>
/// <param name="use">Called with the extensions that something comes from.</param>
/// <param name="findRoutines">The functions and the procedures with a complete name.</param>
internal sealed class ProjectCatalog(
    ICatalog catalog, Func<string, QualifiedName, Element?> find, ImmutableArray<string> searchPath, Action<string>? use = null, Func<QualifiedName, IEnumerable<Element>>? findRoutines = null) : ICatalog
{
    private const int MaximumDepth = 100;

    private readonly ICatalog _catalog = catalog;
    private readonly ConditionalWeakTable<CatalogRoutine, Element> _routines = [];
    private int _depth;

    /// <summary>For the resolution of an element.</summary>
    /// <param name="element">The element, or the part of one.</param>
    /// <param name="context">What the resolution gives.</param>
    public ProjectCatalog(ElementBuilder element, ResolutionContext context)
        : this(
            context.Services.Get<ICatalog>(),
            (scope, name) => context.Symbols.Find(scope, name).Select(context.Symbols.Find).FirstOrDefault(found => found is not null),
            context.Options.SearchPath,
            extension =>
            {
                if (ExtensionKind.IdOf(extension) is var id && context.Symbols.Find(id) is not null)
                {
                    context.AddDependency(element.Id, id, location: element.Origin);
                }
            },
            name => context.Symbols.Find(RoutineDefinition.Scope, name).Select(context.Symbols.Find).OfType<Element>())
    {
    }

    /// <summary>The element that defines a type: itself, the range of a multirange, the table of a row, the element of an array.</summary>
    /// <param name="type">The name in <c>pg_type</c>.</param>
    public Element? FindOwner(QualifiedName type) => FindElement(type) ?? (ElementNameOf(type) is { } element ? FindElement(element) : null);

    /// <summary>
    /// Says that the element uses what was found: the extension that brings it must be there before. An extension that
    /// nobody described counts when the name can come from it.
    /// </summary>
    public void Use<T>(CatalogAnswer<T> answer)
    {
        foreach (var extension in answer.Extensions)
        {
            use?.Invoke(extension);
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

    /// <summary>The element that defines a function that this catalog found, or <see langword="null"/>.</summary>
    public Element? FindOwner(CatalogRoutine routine) => _routines.TryGetValue(routine, out var element) ? element : null;

    /// <summary>The functions of the project and of the catalogs, and those that make a range from its bounds.</summary>
    public CatalogAnswer<CatalogRoutine> FindRoutines(QualifiedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var known = _catalog.FindRoutines(name);
        if (findRoutines is not null && name.Parts.Length == 2)
        {
            foreach (var owner in findRoutines(name))
            {
                var routine = owner.Id.Kind == AggregateKind.KindId ? DescribeAggregate(owner) : Describe(owner);
                _routines.Add(routine, owner);
                known = known with { Items = known.Items.Add(routine) };
            }
        }

        if (name.Parts.Length != 2 || find(RangeTypeKind.ConstructorScope, name) is not { } range)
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
    public bool? Contains(CatalogNameKind kind, QualifiedName name) => FindOwner(kind, name) is not null ? true : _catalog.Contains(kind, name);

    /// <summary>The element of the project with a name that is not one of a type, a function or a relation.</summary>
    public Element? FindOwner(CatalogNameKind kind, QualifiedName name) => kind switch
    {
        CatalogNameKind.Collation when name is { Parts.Length: 2 } => find(CollationKind.KindId, name),
        _ => null,
    };

    /// <summary>The name of the array type of another one.</summary>
    public static QualifiedName ArrayOf(QualifiedName element) => element.Qualifier!.Append("_" + element.Name);

    private Element? FindElement(QualifiedName name) => name is not { Parts.Length: 2 } || name.Parts[0] == CatalogPack.SystemSchema ? null
        : find(TypeNames.Scope, name);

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

    private CatalogRoutine Describe(Element element)
    {
        var arguments = RoutineDefinition.ArgumentsOf(element);
        var isProcedure = element.Id.Kind == ProcedureKind.KindId;
        return new()
        {
            Name = element.Id.Name,
            Kind = isProcedure ? CatalogRoutineKind.Procedure : element.Get(RoutineDefinition.IsWindow) ? CatalogRoutineKind.Window : CatalogRoutineKind.Function,
            Arguments = [.. arguments.Select(argument => new CatalogArgument
            {
                Name = argument.Name,
                Type = Named(argument.Type),
                Mode = argument.Mode switch
                {
                    RoutineArgument.Out => CatalogArgumentMode.Out,
                    RoutineArgument.InOut => CatalogArgumentMode.InOut,
                    RoutineArgument.Variadic => CatalogArgumentMode.Variadic,
                    RoutineArgument.Table => CatalogArgumentMode.Table,
                    _ => CatalogArgumentMode.In,
                },
            })],
            DefaultCount = arguments.Count(argument => argument.Default is not null),
            Returns = element.Get(RoutineDefinition.Returns) is { } returned ? Named(returned) : null,
            ReturnsSet = element.Get(RoutineDefinition.ReturnsSet),
            Volatility = element.Get(RoutineDefinition.Volatility) switch { "immutable" => CatalogVolatility.Immutable, "stable" => CatalogVolatility.Stable, _ => CatalogVolatility.Volatile },
            IsStrict = element.Get(RoutineDefinition.IsStrict),
        };

        // A name that means nothing here stays, and nothing has this type.
        QualifiedName Named(string type) => Resolve(type)?.Name ?? TypeNames.NameOf(type).Name ?? new QualifiedName(type);
    }

    private CatalogRoutine DescribeAggregate(Element element) => new()
    {
        Name = element.Id.Name,
        Kind = CatalogRoutineKind.Aggregate,
        Arguments = [.. AggregateKind.ArgumentsOf(element).Select(argument => new CatalogArgument
        {
            Name = argument.Name,
            Type = Resolve(argument.Type)?.Name ?? new QualifiedName(argument.Type),
            Mode = argument.Mode == RoutineArgument.Variadic ? CatalogArgumentMode.Variadic : CatalogArgumentMode.In,
        })],
        DirectArgumentCount = (int?)element.Get(AggregateKind.DirectCount),
        Returns = ResultOf(element),
        Volatility = CatalogVolatility.Immutable,
    };

    /// <summary>The type that the final function gives, or the one of the state.</summary>
    private QualifiedName? ResultOf(Element aggregate)
    {
        if (aggregate.Get(AggregateKind.FinalFunction) is not { } final)
        {
            return Resolve(aggregate.Get(AggregateKind.StateType)!)?.Name;
        }

        // An aggregate and its function can have the same name.
        if (_depth >= MaximumDepth)
        {
            return null;
        }

        _depth += MaximumDepth;
        try
        {
            var types = AggregateKind.FinalTypesOf(aggregate);
            var found = this.ResolveRoutines(QualifiedName.Parse(final), searchPath, types.Length).Items.Where(item => item.Kind == CatalogRoutineKind.Function).ToList();
            return found.Select(item => item.Returns).Distinct().ToList() is [var only] ? only : null;
        }
        finally
        {
            _depth -= MaximumDepth;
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
            var type = this.ResolveType(name, searchPath).Items.FirstOrDefault();
            return type is null || !isArray ? type : FindTypes(type.Array ?? ArrayOf(type.Name)).Items.FirstOrDefault() ?? type with { Name = ArrayOf(type.Name), Category = 'A', Kind = CatalogTypeKind.Array, Element = type.Name };
        }
        finally
        {
            _depth--;
        }
    }
}
