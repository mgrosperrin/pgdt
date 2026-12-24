using System.Collections.Immutable;

namespace PGDT.Core.Modeling;

/// <summary>An order in which elements can be created, each after what it needs.</summary>
/// <param name="Order">Every element, once.</param>
/// <param name="Broken">
/// The dependencies the order does not respect, because they were part of a cycle: breakable and soft ones, and those
/// of the unbreakable cycles below.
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
    /// An element may depend on itself, such as a recursive function: that is not a cycle. In a real cycle, soft
    /// dependencies give way first, then breakable ones.
    /// </remarks>
    public DependencyOrder Order(IEnumerable<ElementId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var nodes = new SortedSet<ElementId>(ids);
        var active = nodes.ToDictionary(
            id => id,
            id => _byDependent[id].Where(dependency => !dependency.DependsOn.Equals(id) && nodes.Contains(dependency.DependsOn)).ToList());
        var broken = new List<Dependency>();
        var cycles = new List<ImmutableArray<ElementId>>();

        // Each pass removes dependencies from every remaining cycle, so there are at most a few.
        for (var groups = FindCycles(nodes, active); groups.Count > 0; groups = FindCycles(nodes, active))
        {
            foreach (var group in groups)
            {
                if (!Break(group, dependency => dependency.Kind == DependencyKind.Soft)
                    && !Break(group, dependency => dependency.IsBreakable))
                {
                    cycles.Add(ShortestCycle(group, active));
                    Break(group, _ => true);
                }
            }
        }

        return new(Sort(nodes, active), [.. broken.Order()], [.. cycles.OrderBy(cycle => cycle[0])]);

        bool Break(HashSet<ElementId> group, Predicate<Dependency> canBreak)
        {
            var count = broken.Count;
            foreach (var id in group)
            {
                active[id].RemoveAll(dependency =>
                {
                    var remove = group.Contains(dependency.DependsOn) && canBreak(dependency);
                    if (remove)
                    {
                        broken.Add(dependency);
                    }

                    return remove;
                });
            }

            return broken.Count > count;
        }
    }

    /// <inheritdoc />
    public bool Equals(DependencyGraph? other) =>
        other is not null && Dependencies.AsSpan().SequenceEqual(other.Dependencies.AsSpan());

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as DependencyGraph);

    /// <inheritdoc />
    public override int GetHashCode() => Dependencies.Aggregate(Dependencies.Length, HashCode.Combine);

    private static ImmutableArray<ElementId> Sort(SortedSet<ElementId> nodes, Dictionary<ElementId, List<Dependency>> active)
    {
        var missing = nodes.ToDictionary(id => id, id => active[id].Select(dependency => dependency.DependsOn).Distinct().Count());
        var dependents = active.SelectMany(entry => entry.Value).ToLookup(dependency => dependency.DependsOn, dependency => dependency.Dependent);
        var ready = new SortedSet<ElementId>(nodes.Where(id => missing[id] == 0));
        var order = ImmutableArray.CreateBuilder<ElementId>(nodes.Count);
        while (ready.Min is { } next)
        {
            ready.Remove(next);
            order.Add(next);
            foreach (var dependent in dependents[next].Distinct())
            {
                if (--missing[dependent] == 0)
                {
                    ready.Add(dependent);
                }
            }
        }

        return order.ToImmutable();
    }

    /// <summary>
    /// The groups of elements that all need each other (Tarjan's strongly connected components), without recursion so
    /// that long chains do not overflow the stack.
    /// </summary>
    private static List<HashSet<ElementId>> FindCycles(SortedSet<ElementId> nodes, Dictionary<ElementId, List<Dependency>> active)
    {
        var groups = new List<HashSet<ElementId>>();
        var indexes = new Dictionary<ElementId, int>();
        var lowest = new Dictionary<ElementId, int>();
        var onPath = new HashSet<ElementId>();
        var path = new Stack<ElementId>();
        var calls = new Stack<(ElementId Id, int Next)>();

        foreach (var root in nodes)
        {
            if (!indexes.ContainsKey(root))
            {
                Enter(root);
            }

            while (calls.TryPop(out var call))
            {
                var (id, next) = call;
                if (next < active[id].Count)
                {
                    calls.Push((id, next + 1));
                    var target = active[id][next].DependsOn;
                    if (!indexes.TryGetValue(target, out var targetIndex))
                    {
                        Enter(target);
                    }
                    else if (onPath.Contains(target))
                    {
                        lowest[id] = Math.Min(lowest[id], targetIndex);
                    }

                    continue;
                }

                if (calls.TryPeek(out var caller))
                {
                    lowest[caller.Id] = Math.Min(lowest[caller.Id], lowest[id]);
                }

                if (lowest[id] == indexes[id])
                {
                    var group = new HashSet<ElementId>();
                    ElementId member;
                    do
                    {
                        member = path.Pop();
                        onPath.Remove(member);
                        group.Add(member);
                    }
                    while (!member.Equals(id));

                    if (group.Count > 1)
                    {
                        groups.Add(group);
                    }
                }
            }
        }

        return groups;

        void Enter(ElementId id)
        {
            indexes[id] = lowest[id] = indexes.Count;
            path.Push(id);
            onPath.Add(id);
            calls.Push((id, 0));
        }
    }

    /// <summary>The shortest cycle through the smallest id of a group.</summary>
    private static ImmutableArray<ElementId> ShortestCycle(HashSet<ElementId> group, Dictionary<ElementId, List<Dependency>> active)
    {
        var start = group.Min()!;
        var cameFrom = new Dictionary<ElementId, ElementId>();
        var pending = new Queue<ElementId>([start]);
        while (pending.TryDequeue(out var id))
        {
            foreach (var next in active[id].Select(dependency => dependency.DependsOn).Where(group.Contains))
            {
                if (next.Equals(start))
                {
                    var cycle = new List<ElementId> { id };
                    while (!id.Equals(start))
                    {
                        id = cameFrom[id];
                        cycle.Add(id);
                    }

                    cycle.Reverse();
                    return [.. cycle];
                }

                if (cameFrom.TryAdd(next, id))
                {
                    pending.Enqueue(next);
                }
            }
        }

        throw new InvalidOperationException("The elements do not form a cycle.");
    }
}
