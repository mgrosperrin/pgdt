using System.Collections.Immutable;

namespace PGDT.Core.Modeling;

/// <summary>The algorithm of <see cref="DependencyGraph.Order"/>, on numbers: an element is its place among sorted ids.</summary>
internal sealed class DependencyOrdering
{
    /// <summary>Errors to fix by hand: more would not help, and their number can grow with the square of the elements.</summary>
    private const int MaximumCycles = 20;

    /// <summary>From this size on, cycles are broken in a good way instead of the best one, to stay fast.</summary>
    private const int MaximumExactGroup = 200;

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

    /// <summary>From the strongest to the weakest.</summary>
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
        var pending = new Stack<SortedSet<int>>(FindGroups([.. Enumerable.Range(0, _ids.Length)], Strength.Hard));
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
            foreach (var rest in FindGroups(group, Strength.Hard))
            {
                pending.Push(rest);
            }
        }

        return [.. cycles.OrderBy(cycle => cycle, Comparer<int[]>.Create((left, right) => left.AsSpan().SequenceCompareTo(right)))];
    }

    /// <summary>
    /// Drops dependencies until there is no cycle, breakable ones only where dropping soft ones is not enough, then
    /// takes the smallest element that needs nothing, again and again.
    /// </summary>
    private List<int> Sort()
    {
        BreakCycles(Strength.Breakable);
        BreakCycles(Strength.Soft);

        var order = new List<int>(_ids.Length);
        var missing = _needs.Select(needs => needs.Count).ToArray();
        var dependents = _needs.SelectMany((needs, number) => needs.Select(need => (need.To, From: number))).ToLookup(edge => edge.To, edge => edge.From);
        var ready = new SortedSet<int>(Enumerable.Range(0, _ids.Length).Where(number => missing[number] == 0));
        while (ready.Count > 0)
        {
            var next = ready.Min;
            ready.Remove(next);
            order.Add(next);
            foreach (var dependent in dependents[next])
            {
                if (--missing[dependent] == 0)
                {
                    ready.Add(dependent);
                }
            }
        }

        return order;
    }

    /// <summary>
    /// Drops the dependencies of one strength that cycles need, when the stronger ones form no cycle. Only
    /// dependencies inside a cycle are dropped.
    /// </summary>
    private void BreakCycles(Strength weakest)
    {
        var pending = new Stack<SortedSet<int>>(FindGroups([.. Enumerable.Range(0, _ids.Length)], weakest));
        while (pending.TryPop(out var group))
        {
            if (group.Count > MaximumExactGroup)
            {
                BreakLargeGroup(group, weakest);
                continue;
            }

            // The best element comes first: what it needs in the group is dropped. The rest can still have cycles.
            var first = group.Where(member => CountInside(member, group, stronger: true) == 0)
                .MinBy(member => (CountInside(member, group, stronger: false), member));
            _needs[first].RemoveAll(need => need.Strength == weakest && group.Contains(need.To));
            group.Remove(first);
            foreach (var rest in FindGroups(group, weakest))
            {
                pending.Push(rest);
            }
        }

        int CountInside(int member, SortedSet<int> group, bool stronger) =>
            _needs[member].Count(need => (stronger ? need.Strength < weakest : need.Strength == weakest) && group.Contains(need.To));
    }

    /// <summary>
    /// The same for a group where looking for the remaining cycles after each element would take too long: takes the
    /// element that misses the fewest dependencies, again and again.
    /// </summary>
    private void BreakLargeGroup(SortedSet<int> group, Strength weakest)
    {
        var missing = group.ToDictionary(member => member, _ => (Stronger: 0, Weakest: 0));
        var dependents = new Dictionary<int, List<(int From, Strength Strength)>>();
        foreach (var member in group)
        {
            foreach (var need in _needs[member].Where(need => need.Strength <= weakest && group.Contains(need.To)))
            {
                Count(member, need.Strength, 1);
                if (!dependents.TryGetValue(need.To, out var list))
                {
                    dependents.Add(need.To, list = []);
                }

                list.Add((member, need.Strength));
            }
        }

        var ready = new SortedSet<(int Missing, int Member)>(
            missing.Where(entry => entry.Value.Stronger == 0).Select(entry => (entry.Value.Weakest, entry.Key)));
        var rest = new HashSet<int>(group);
        while (ready.Count > 0)
        {
            var next = ready.Min;
            ready.Remove(next);
            rest.Remove(next.Member);
            _needs[next.Member].RemoveAll(need => need.Strength == weakest && rest.Contains(need.To));
            foreach (var (from, strength) in dependents.GetValueOrDefault(next.Member) ?? [])
            {
                if (rest.Contains(from))
                {
                    ready.Remove((missing[from].Weakest, from));
                    Count(from, strength, -1);
                    if (missing[from].Stronger == 0)
                    {
                        ready.Add((missing[from].Weakest, from));
                    }
                }
            }
        }

        void Count(int member, Strength strength, int change)
        {
            var (stronger, same) = missing[member];
            missing[member] = strength < weakest ? (stronger + change, same) : (stronger, same + change);
        }
    }

    /// <summary>
    /// The groups of elements that all need each other, through dependencies that are at least that strong (Tarjan's strongly connected components), without recursion so
    /// that long chains do not overflow the stack.
    /// </summary>
    private List<SortedSet<int>> FindGroups(SortedSet<int> nodes, Strength weakest)
    {
        var groups = new List<SortedSet<int>>();
        var edges = nodes.ToDictionary(node => node, node => _needs[node]
            .Where(need => need.Strength <= weakest && nodes.Contains(need.To)).Select(need => need.To).ToArray());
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
