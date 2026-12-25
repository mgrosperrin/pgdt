using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace PGDT.Core.Modeling;

/// <summary>
/// The description of a database structure: elements and the dependencies between them. Immutable, safe to share
/// between threads, and independent of the order in which it was built.
/// </summary>
public sealed class Model : IEquatable<Model>
{
    private readonly Dictionary<ElementId, Element> _byId = [];
    private readonly Dictionary<ElementId, Element> _parents = [];
    private readonly ILookup<string, Element> _byKind;

    internal Model(IEnumerable<Element> elements, IEnumerable<Dependency> dependencies)
    {
        Elements = [.. elements.OrderBy(element => element.Id)];
        foreach (var element in Elements)
        {
            Index(element, parent: null);
        }

        _byKind = Elements.SelectMany(element => element.SelfAndDescendants()).OrderBy(element => element.Id)
            .ToLookup(element => element.Id.Kind, StringComparer.Ordinal);

        // What comes with an element cannot exist before it.
        Dependencies = new(dependencies.Concat(Elements.SelectMany(element => element.SelfAndDescendants())
            .Where(element => element.ImpliedBy is not null)
            .Select(element => new Dependency(element.Id, element.ImpliedBy!, DependencyKind.Automatic))));
    }

    /// <summary>Creates a Model of finished elements. <see cref="ModelBuilder"/> can also change them.</summary>
    /// <exception cref="InvalidOperationException">Two elements have the same id.</exception>
    public static Model Create(IEnumerable<Element> elements, IEnumerable<Dependency> dependencies)
    {
        ArgumentNullException.ThrowIfNull(elements);
        ArgumentNullException.ThrowIfNull(dependencies);
        return new(elements, dependencies);
    }

    /// <summary>A Model without elements.</summary>
    public static Model Empty { get; } = new([], []);

    /// <summary>The top-level elements, sorted by id.</summary>
    public ImmutableArray<Element> Elements { get; }

    /// <summary>Which element needs which.</summary>
    public DependencyGraph Dependencies { get; }

    /// <summary>The element with an id, at any level, or <see langword="null"/>.</summary>
    public Element? Find(ElementId id) => _byId.GetValueOrDefault(id);

    /// <summary>The element with an id, at any level.</summary>
    public bool TryFind(ElementId id, [NotNullWhen(true)] out Element? element) => _byId.TryGetValue(id, out element);

    /// <summary>All elements of a kind, at any level, sorted by id.</summary>
    public IEnumerable<Element> OfKind(string kind) => _byKind[kind];

    /// <summary>The element that contains a child, or <see langword="null"/> for a top-level or unknown one.</summary>
    public Element? ParentOf(ElementId id) => _parents.GetValueOrDefault(id);

    /// <summary>The top-level element that contains an element; the id itself when it is top-level or unknown.</summary>
    public ElementId TopLevelOf(ElementId id)
    {
        while (_parents.TryGetValue(id, out var parent))
        {
            id = parent.Id;
        }

        return id;
    }

    /// <summary>
    /// The order in which the top-level elements can be created. Children count for their parent. What an implied
    /// element needs must be there before the element that brings it.
    /// </summary>
    public DependencyOrder CreationOrder()
    {
        var inherited = Dependencies.Dependencies
            .Select(dependency => dependency with { Dependent = Source(dependency.Dependent), DependsOn = TopLevelOf(dependency.DependsOn) })
            .Where(dependency => !dependency.Dependent.Equals(Source(dependency.DependsOn)));
        return new DependencyGraph(Dependencies.Dependencies.Concat(inherited)).Lift(TopLevelOf).Order(Elements.Select(element => element.Id));

        ElementId Source(ElementId id)
        {
            id = TopLevelOf(id);
            for (var step = 0; step < Elements.Length && Find(id)?.ImpliedBy is { } source; step++)
            {
                id = TopLevelOf(source);
            }

            return id;
        }
    }

    /// <summary>A builder that starts with the content of this Model.</summary>
    public ModelBuilder ToBuilder() => new(this);

    /// <inheritdoc />
    public bool Equals(Model? other) => ReferenceEquals(this, other)
        || (other is not null
            && Elements.AsSpan().SequenceEqual(other.Elements.AsSpan())
            && Dependencies.Equals(other.Dependencies));

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as Model);

    /// <inheritdoc />
    public override int GetHashCode() => Elements.Aggregate(Elements.Length, HashCode.Combine);

    private void Index(Element element, Element? parent)
    {
        if (!_byId.TryAdd(element.Id, element))
        {
            throw new InvalidOperationException($"The Model has two elements {element.Id}.");
        }

        if (parent is not null)
        {
            _parents.Add(element.Id, parent);
        }

        foreach (var child in element.Children)
        {
            Index(child, element);
        }
    }
}
