using System.Collections.Immutable;

namespace PGDT.Core.Modeling;

/// <summary>An order in which elements can be created, each after what it needs.</summary>
/// <param name="Order">Every element, once.</param>
/// <param name="Broken">
/// The dependencies that the order does not respect. They are breakable or soft, or part of a cycle below.
/// </param>
/// <param name="Cycles">
/// The cycles that cannot be broken. Each lists its members: every one needs the next, and the last needs the first.
/// </param>
public sealed record DependencyOrder(
    ImmutableArray<ElementId> Order,
    ImmutableArray<Dependency> Broken,
    ImmutableArray<ImmutableArray<ElementId>> Cycles);

/// <summary>Which element needs which. Immutable, and independent of the order in which dependencies are given.</summary>
public sealed class DependencyGraph : IEquatable<DependencyGraph>
{
    private readonly ILookup<ElementId, Dependency> _byDependent;
    private readonly ILookup<ElementId, Dependency> _byDependsOn;

    /// <summary>Creates a graph; duplicates are removed.</summary>
    public DependencyGraph(IEnumerable<Dependency> dependencies)
    {
        // Among duplicates, keep the first location so that the result does not depend on the input order.
        Dependencies = [.. dependencies
            .OrderBy(dependency => dependency)
            .ThenBy(dependency => dependency.Location is null)
            .ThenBy(dependency => dependency.Location?.Path, StringComparer.Ordinal)
            .ThenBy(dependency => dependency.Location?.Span)
            .Distinct()];
        _byDependent = Dependencies.ToLookup(dependency => dependency.Dependent);
        _byDependsOn = Dependencies.ToLookup(dependency => dependency.DependsOn);
    }

    /// <summary>A graph without dependencies.</summary>
    public static DependencyGraph Empty { get; } = new([]);

    /// <summary>All dependencies, sorted.</summary>
    public ImmutableArray<Dependency> Dependencies { get; }

    /// <summary>What an element needs.</summary>
    public IEnumerable<Dependency> DependenciesOf(ElementId id) => _byDependent[id];

    /// <summary>What needs an element.</summary>
    public IEnumerable<Dependency> DependentsOf(ElementId id) => _byDependsOn[id];

    /// <summary>Everything that needs the elements, directly or not, except through soft dependencies.</summary>
    public ImmutableSortedSet<ElementId> AllDependentsOf(IEnumerable<ElementId> ids)
    {
        var found = new HashSet<ElementId>();
        var pending = new Stack<ElementId>(ids);
        while (pending.TryPop(out var id))
        {
            foreach (var dependency in _byDependsOn[id])
            {
                if (dependency.Kind != DependencyKind.Soft && found.Add(dependency.Dependent))
                {
                    pending.Push(dependency.Dependent);
                }
            }
        }

        return [.. found];
    }

    /// <summary>
    /// The graph with each element replaced by another one, typically a child by its parent. Dependencies of an
    /// element on itself disappear.
    /// </summary>
    public DependencyGraph Lift(Func<ElementId, ElementId> replace) => new(Dependencies
        .Select(dependency => dependency with
        {
            Dependent = replace(dependency.Dependent),
            DependsOn = replace(dependency.DependsOn),
        })
        .Where(dependency => !dependency.Dependent.Equals(dependency.DependsOn)));

    /// <summary>
    /// Orders elements so that each comes after what it needs. The order only depends on the graph and on the set of
    /// elements: among those that could come next, the smallest id is first.
    /// </summary>
    /// <remarks>
    /// An element may depend on itself, such as a recursive function: that is not a cycle. In a real cycle, the element
    /// that breaks the fewest dependencies comes first; soft ones count less than breakable ones.
    /// </remarks>
    public DependencyOrder Order(IEnumerable<ElementId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var order = new DependencyOrdering([.. ids.Distinct().Order()], id => _byDependent[id]);
        var positions = order.Order.Select((id, position) => (id, position)).ToDictionary(item => item.id, item => item.position);
        return new(
            order.Order,
            [.. Dependencies.Where(dependency => positions.TryGetValue(dependency.Dependent, out var dependent)
                && positions.TryGetValue(dependency.DependsOn, out var dependsOn)
                && dependent < dependsOn)],
            order.Cycles);
    }

    /// <inheritdoc />
    public bool Equals(DependencyGraph? other) =>
        other is not null && Dependencies.AsSpan().SequenceEqual(other.Dependencies.AsSpan());

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as DependencyGraph);

    /// <inheritdoc />
    public override int GetHashCode() => Dependencies.Aggregate(Dependencies.Length, HashCode.Combine);
}
