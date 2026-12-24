using System.Collections.Immutable;

namespace PGDT.Core.Modeling;

/// <summary>The algorithm of <see cref="DependencyGraph.Order"/>, on numbers: an element is its place among sorted ids.</summary>
internal sealed class DependencyOrdering
{
    /// <summary>Errors to fix by hand: more would not help, and their number can grow with the square of the elements.</summary>
    private const int MaximumCycles = 20;

    private readonly ImmutableArray<ElementId> _ids;
    private readonly List<(int To, Strength Strength)>[] _needs;

    public DependencyOrdering(ImmutableArray<ElementId> ids, Func<ElementId, IEnumerable<Dependency>> dependenciesOf)
    {
        _ids = ids;
        var numbers = ids.Select((id, number) => (id, number)).ToDictionary(item => item.id, item => item.number);
        _needs = [.. ids.Select((id, number) => dependenciesOf(id)
            .Where(dependency => numbers.TryGetValue(dependency.DependsOn, out var needed) && needed != number)
            .Select(dependency => (numbers[dependency.DependsOn], dependency.Kind == DependencyKind.Soft ? Strength.Soft
                : dependency.IsBreakable ? Strength.Breakable
                : Strength.Hard))
            .ToList())];
        Cycles = [.. RemoveHardCycles().Select(cycle => cycle.Select(number => ids[number]).ToImmutableArray())];
        Order = [.. Sort().Select(number => ids[number])];
    }

    private enum Strength
    {
        Hard,
        Breakable,
        Soft,
    }

    public ImmutableArray<ElementId> Order { get; }

    public ImmutableArray<ImmutableArray<ElementId>> Cycles { get; }

    /// <summary>Finds the cycles that nothing can break, and removes a dependency of each so that an order exists.</summary>
    private List<int[]> RemoveHardCycles()
    {
        var cycles = new List<int[]>();
        var pending = new Stack<SortedSet<int>>(FindGroups([.. Enumerable.Range(0, _ids.Length)], hardOnly: true));
        while (pending.TryPop(out var group))
        {
            if (cycles.Count == MaximumCycles)
            {
                foreach (var member in group)
                {
                    _needs[member].RemoveAll(need => need.Strength == Strength.Hard && group.Contains(need.To));
                }

                continue;
            }

            var cycle = ShortestCycle(group);
            cycles.Add(cycle);
            _needs[cycle[^1]].RemoveAll(need => need.Strength == Strength.Hard && need.To == cycle[0]);
            foreach (var rest in FindGroups(group, hardOnly: true))
            {
                pending.Push(rest);
            }
        }

        return [.. cycles.OrderBy(cycle => cycle, Comparer<int[]>.Create((left, right) => left.AsSpan().SequenceCompareTo(right)))];
    }

    private List<int> Sort()
    {
        var order = new List<int>(_ids.Length);
        var isDone = new bool[_ids.Length];
        var missing = _needs.Select(needs => needs.Count).ToArray();
        var dependents = _needs.SelectMany((needs, number) => needs.Select(need => (need.To, From: number))).ToLookup(edge => edge.To, edge => edge.From);
        var ready = new SortedSet<int>(Enumerable.Range(0, _ids.Length).Where(number => missing[number] == 0));
        while (order.Count < _ids.Length)
        {
            if (ready.Count == 0)
            {
                ready.UnionWith(BreakCycles(isDone));
            }

            var next = ready.Min;
            ready.Remove(next);
            isDone[next] = true;
            order.Add(next);
            foreach (var dependent in dependents[next])
            {
                if (--missing[dependent] == 0 && !isDone[dependent])
                {
                    ready.Add(dependent);
                }
            }
        }

        return order;
    }

    /// <summary>
    /// The best element of each cycle that needs nothing outside itself. What merely comes after a cycle keeps waiting,
    /// so that its dependencies are respected.
    /// </summary>
    private IEnumerable<int> BreakCycles(bool[] isDone)
    {
        SortedSet<int> rest = [.. Enumerable.Range(0, _ids.Length).Where(number => !isDone[number])];
        foreach (var group in FindGroups(rest, hardOnly: false))
        {
            if (group.All(member => _needs[member].All(need => isDone[need.To] || group.Contains(need.To))))
            {
                yield return group.MinBy(member => (Missing(member, Strength.Hard), Missing(member, Strength.Breakable), Missing(member, Strength.Soft), member));
            }
        }

        int Missing(int member, Strength strength) => _needs[member].Count(need => need.Strength == strength && !isDone[need.To]);
    }

    /// <summary>
    /// The groups of elements that all need each other (Tarjan's strongly connected components), without recursion so
    /// that long chains do not overflow the stack.
    /// </summary>
    private List<SortedSet<int>> FindGroups(SortedSet<int> nodes, bool hardOnly)
    {
        var groups = new List<SortedSet<int>>();
        var edges = nodes.ToDictionary(node => node, node => _needs[node]
            .Where(need => (!hardOnly || need.Strength == Strength.Hard) && nodes.Contains(need.To)).Select(need => need.To).ToArray());
        var indexes = new Dictionary<int, int>();
        var lowest = new Dictionary<int, int>();
        var onPath = new HashSet<int>();
        var path = new Stack<int>();
        var calls = new Stack<(int Node, int Next)>();

        foreach (var root in nodes)
        {
            if (!indexes.ContainsKey(root))
            {
                Enter(root);
            }

            while (calls.TryPop(out var call))
            {
                var (node, next) = call;
                if (next < edges[node].Length)
                {
                    calls.Push((node, next + 1));
                    var target = edges[node][next];
                    if (!indexes.TryGetValue(target, out var targetIndex))
                    {
                        Enter(target);
                    }
                    else if (onPath.Contains(target))
                    {
                        lowest[node] = Math.Min(lowest[node], targetIndex);
                    }

                    continue;
                }

                if (calls.TryPeek(out var caller))
                {
                    lowest[caller.Node] = Math.Min(lowest[caller.Node], lowest[node]);
                }

                if (lowest[node] == indexes[node])
                {
                    var group = new SortedSet<int>();
                    int member;
                    do
                    {
                        member = path.Pop();
                        onPath.Remove(member);
                        group.Add(member);
                    }
                    while (member != node);

                    if (group.Count > 1)
                    {
                        groups.Add(group);
                    }
                }
            }
        }

        return groups;

        void Enter(int node)
        {
            indexes[node] = lowest[node] = indexes.Count;
            path.Push(node);
            onPath.Add(node);
            calls.Push((node, 0));
        }
    }

    /// <summary>The shortest cycle of hard dependencies through the smallest element of a group.</summary>
    private int[] ShortestCycle(SortedSet<int> group)
    {
        var start = group.Min;
        var cameFrom = new Dictionary<int, int>();
        var pending = new Queue<int>([start]);
        while (pending.TryDequeue(out var node))
        {
            foreach (var next in _needs[node].Where(need => need.Strength == Strength.Hard && group.Contains(need.To)).Select(need => need.To))
            {
                if (next == start)
                {
                    var cycle = new List<int> { node };
                    while (node != start)
                    {
                        node = cameFrom[node];
                        cycle.Add(node);
                    }

                    cycle.Reverse();
                    return [.. cycle];
                }

                if (cameFrom.TryAdd(next, node))
                {
                    pending.Enqueue(next);
                }
            }
        }

        throw new InvalidOperationException("The elements do not form a cycle.");
    }
}
