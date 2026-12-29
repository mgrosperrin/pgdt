using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;

namespace PGDT.Deployment;

/// <summary>
/// Orders operations. The phase comes first. Inside a phase, the Source says what must exist before something is made,
/// and the Target what must go before something is dropped.
/// </summary>
internal sealed class OperationOrdering
{
    private readonly ElementKindRegistry _kinds;
    private readonly PlanningContext _context;
    private readonly ImmutableArray<Operation> _operations;

    // The places of the operations that make an element of the Source, and that drop one of the Target.
    private readonly ILookup<ElementId, int> _makers;
    private readonly ILookup<ElementId, int> _droppers;
    private readonly Dictionary<ElementId, int> _replacements;
    private readonly HashSet<(int Before, int After)> _hard = [];
    private readonly HashSet<(int Before, int After)> _soft = [];

    public OperationOrdering(
        ElementKindRegistry kinds, PlanningContext context, ImmutableArray<Operation> operations)
    {
        (_kinds, _context, _operations) = (kinds, context, operations);
        var places = operations.Select((operation, place) => (operation, place)).ToList();
        _makers = places.Where(item => item.operation.Kind != OperationKind.Drop).ToLookup(item => item.operation.Element, item => item.place);
        _droppers = places.Where(item => item.operation.Kind == OperationKind.Drop && context.Target.Find(item.operation.Element) is not null)
            .ToLookup(item => item.operation.Element, item => item.place);
        _replacements = places.GroupBy(item => item.operation.Element)
            .Select(group => (Id: group.Key, Created: group.FirstOrDefault(item => item.operation.Kind == OperationKind.Create), Dropped: group.LastOrDefault(item => item.operation.Kind == OperationKind.Drop)))
            .Where(item => item.Created.operation is not null && item.Dropped.operation is not null && item.Dropped.place > item.Created.place)
            .ToDictionary(item => item.Id, item => item.Dropped.place);
    }

    /// <summary>The elements that are made before their old version goes, and the operation that drops it.</summary>
    public IEnumerable<ElementId> Replaced => _replacements.Keys;

    /// <summary>The operations in order.</summary>
    /// <param name="cycle">The elements that need each other, when no order works.</param>
    public ImmutableArray<Operation> Order(out ImmutableArray<ElementId> cycle)
    {
        var creation = _context.Source.CreationOrder();
        AddElementRules();
        AddSourceRules(creation.Broken.Select(dependency => (dependency.Dependent, dependency.DependsOn)).ToHashSet());
        AddTargetRules();
        AddOwnRules();
        AddNameRules();
        AddCompletionRules();
        AddPlaceRules();
        var removal = _context.Target.CreationOrder().Order.Reverse();
        var made = creation.Order.Select((id, rank) => (id, rank)).ToDictionary(item => item.id, item => item.rank);
        var gone = removal.Select((id, rank) => (id, rank)).ToDictionary(item => item.id, item => item.rank);
        var ranks = _operations.Select((operation, place) => operation.Kind == OperationKind.Drop
            ? (operation.NonTransactional, 0, gone.GetValueOrDefault(_context.Target.TopLevelOf(operation.Element)), place)
            : (operation.NonTransactional, _kinds.Get(operation.Element.Kind).AffectsNewElements ? 1 : 2, made.GetValueOrDefault(_context.Source.TopLevelOf(operation.Element)), place)).ToArray();

        // A soft dependency, such as a table in the body of a function, is only a preference.
        var order = Sort([.. _hard, .. _soft], ranks) ?? Sort(_hard, ranks);
        cycle = order is null ? FindCycle() : [];
        order ??= [.. Enumerable.Range(0, _operations.Length)];
        var early = FindEarly(order);
        return [.. order.Select(place => early.Contains(place) ? _operations[place] with { Settings = _operations[place].SettingsWhenEarly } : _operations[place])];
    }

    /// <summary>The operations that come before something that they prefer to have, and that have other settings then.</summary>
    private HashSet<int> FindEarly(List<int> order)
    {
        var positions = order.Select((place, position) => (place, position)).ToDictionary(item => item.place, item => (_operations[item.place].Phase, item.position));
        return [.. _context.Source.Dependencies.Dependencies.Where(dependency => dependency.Kind == DependencyKind.Soft).SelectMany(dependency =>
        {
            var waiting = MakersOf(dependency.Dependent).Where(place => !_operations[place].SettingsWhenEarly.IsEmpty).ToList();
            return waiting.Count == 0 ? [] : MakersOf(dependency.DependsOn).SelectMany(needed => waiting.Where(place => positions[place].CompareTo(positions[needed]) < 0));
        })];
    }

    /// <summary>The operations of one element stay in the order of its kind, inside those of what contains it.</summary>
    private void AddElementRules()
    {
        foreach (var group in _operations.Select((operation, place) => (operation, place)).GroupBy(item => item.operation.Element))
        {
            int[] places = [.. group.Select(item => item.place)];
            foreach (var (first, second) in places.Zip(places.Skip(1)))
            {
                Add(first, second);
            }

            for (var parent = ParentOf(group.Key); parent is not null; parent = ParentOf(parent))
            {
                foreach (var around in _makers[parent].Concat(_droppers[parent]))
                {
                    foreach (var place in places)
                    {
                        switch (_operations[around].Kind)
                        {
                            case OperationKind.Create when _operations[place].Kind != OperationKind.Drop:
                                Add(around, place);
                                break;
                            case OperationKind.Drop when _operations[place].Kind == OperationKind.Drop:
                                Add(place, around);
                                break;
                        }
                    }
                }
            }
        }

        ElementId? ParentOf(ElementId id) => (_context.Source.ParentOf(id) ?? _context.Target.ParentOf(id))?.Id;
    }

    /// <summary>
    /// PostgreSQL puts a new part after the others, so the order in which they are added stays for ever. Comes after the
    /// other rules: a generated column waits for the columns that it reads, even when the project has them after it.
    /// </summary>
    private void AddPlaceRules()
    {
        var added = _operations.Select((operation, place) => (operation, place))
            .Where(item => item.operation.Kind == OperationKind.Create && _context.Source.ParentOf(item.operation.Element) is not null)
            .Select(item => (item.place, item.operation.Element.Kind, Parent: _context.Source.ParentOf(item.operation.Element)!.Id, Rank: _kinds.Get(item.operation.Element.Kind).GetPlace(_context.Source.Find(item.operation.Element)!)))
            .Where(item => item.Rank > 0);
        foreach (var parts in added.GroupBy(item => (item.Kind, item.Parent)).Where(parts => parts.Skip(1).Any()))
        {
            List<int> waiting = [.. parts.OrderBy(item => item.Rank).Select(item => item.place)];
            var after = _hard.ToLookup(rule => rule.Before, rule => rule.After);
            var needed = waiting.ToDictionary(place => place, _ => new HashSet<int>());
            foreach (var place in waiting)
            {
                foreach (var other in FindAfter(place, after))
                {
                    if (needed.TryGetValue(other, out var before))
                    {
                        before.Add(place);
                    }
                }
            }

            int? last = null;
            while (waiting.Count > 0)
            {
                // Without one, the other rules have no order: the user hears of it.
                var next = waiting.FindIndex(place => !needed[place].Overlaps(waiting)) is >= 0 and var index ? index : 0;
                if (last is { } previous)
                {
                    Add(previous, waiting[next]);
                }

                last = waiting[next];
                waiting.RemoveAt(next);
            }
        }

        static HashSet<int> FindAfter(int place, ILookup<int, int> after)
        {
            var found = new HashSet<int>();
            var next = new Stack<int>(after[place]);
            while (next.TryPop(out var other))
            {
                if (found.Add(other))
                {
                    foreach (var item in after[other])
                    {
                        next.Push(item);
                    }
                }
            }

            return found;
        }
    }

    private void AddSourceRules(HashSet<(ElementId Dependent, ElementId DependsOn)> broken)
    {
        var source = _context.Source;
        var overloads = _droppers.Where(group => group.Key.Signature is not null).ToLookup(group => group.Key.Name, group => group.Key);
        foreach (var dependency in source.Dependencies.Dependencies)
        {
            var isPreference = dependency.Kind == DependencyKind.Soft || dependency.IsBreakable && broken.Contains((source.TopLevelOf(dependency.Dependent), source.TopLevelOf(dependency.DependsOn)));
            var makers = MakersOf(dependency.DependsOn).ToList();
            var others = MakersOf(dependency.Dependent).ToList();
            if (makers.SequenceEqual(others))
            {
                // The columns of a partition come with those of its table.
                continue;
            }

            foreach (var needed in makers)
            {
                foreach (var dependent in others)
                {
                    Add(needed, dependent, isPreference);
                }
            }

            // As long as a function with the same name is there, f(1) can mean that one.
            foreach (var other in dependency.DependsOn.Signature is null || dependency.Kind == DependencyKind.Soft ? [] : overloads[dependency.DependsOn.Name].Where(other => !IsLeft(dependency.Dependent, other)))
            {
                foreach (var dependent in others)
                {
                    Add(_droppers[other].First(), dependent);
                }
            }
        }

        // One change makes the element stop to use the function, which can only go after.
        bool IsLeft(ElementId id, ElementId routine) => !_droppers[id].Any() && !_makers[id].Any(place => _operations[place].Leaves.Contains(routine))
            && _context.Target.Dependencies.DependenciesOf(id).Any(dependency => dependency.DependsOn.Equals(routine));
    }

    /// <summary>The operations after which an element of the Source is there, as it must be.</summary>
    private IEnumerable<int> MakersOf(ElementId id)
    {
        for (var steps = 0; steps < 100; steps++)
        {
            for (var current = id; current is not null; current = _context.Source.ParentOf(current)?.Id)
            {
                // What follows the creation of its parent, such as a comment, is not what others need, nor what only removes something.
                var places = _makers[current].Where(place => _operations[place].Leaves.IsEmpty && (current.Equals(id) && !IsCreatedWithParent(id) && !IsCompletion(place)) || _operations[place].Kind == OperationKind.Create);
                if (places.Any())
                {
                    return places;
                }
            }

            // It comes with another element, as does a column of a partition.
            if ((_context.Source.Find(id)?.ImpliedBy ?? _context.Source.Find(_context.Source.TopLevelOf(id))?.ImpliedBy) is not { } origin)
            {
                break;
            }

            id = origin;
        }

        return [];
    }

    private bool IsCreatedWithParent(ElementId id)
    {
        for (var parent = _context.Source.ParentOf(id)?.Id; parent is not null; parent = _context.Source.ParentOf(parent)?.Id)
        {
            if (_makers[parent].Any(place => _operations[place].Kind == OperationKind.Create))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether an operation is on an element after its old version is dropped: what went from one to the other did not wait for it.</summary>
    private bool IsCompletion(int place) => _replacements.TryGetValue(_operations[place].Element, out var dropped) && place > dropped;

    /// <summary>What uses an element that is replaced waits until it is complete, unless the replacement waits for it.</summary>
    private void AddCompletionRules()
    {
        foreach (var (id, dropped) in _replacements)
        {
            var completions = _makers[id].Where(place => place > dropped).ToList();
            if (completions.Count == 0)
            {
                continue;
            }

            var next = _hard.ToLookup(rule => rule.Before, rule => rule.After);
            var parts = _context.Source.Find(id)!.SelfAndDescendants().Select(element => element.Id).ToHashSet();
            var waiting = parts.SelectMany(part => _makers[part]).Concat(parts.SelectMany(_context.Source.Dependencies.DependentsOf)
                .Where(dependency => dependency.Kind != DependencyKind.Soft).SelectMany(dependency => MakersOf(dependency.Dependent)));
            foreach (var place in waiting.Distinct().Where(place => !completions.Contains(place)).ToList())
            {
                if (!Reaches(place, completions[^1], next))
                {
                    Add(completions[^1], place);
                }
            }
        }

        static bool Reaches(int from, int to, ILookup<int, int> next)
        {
            var seen = new HashSet<int> { from };
            var waiting = new Queue<int>(seen);
            while (waiting.TryDequeue(out var place))
            {
                if (place == to)
                {
                    return true;
                }

                foreach (var after in next[place].Where(seen.Add))
                {
                    waiting.Enqueue(after);
                }
            }

            return false;
        }
    }

    private void AddTargetRules()
    {
        var target = _context.Target;
        var breakers = _operations.Select((operation, place) => (operation, place))
            .Where(item => item.operation is { BreaksDependents: true, Kind: not OperationKind.Drop } && target.Find(item.operation.Element) is not null)
            .ToLookup(item => item.operation.Element, item => item.place);
        foreach (var dependency in target.Dependencies.Dependencies.Where(dependency => dependency.Kind != DependencyKind.Soft))
        {
            // The sequence of a serial column belongs to it, and the column uses the sequence: the change of the column comes first.
            var isMutual = dependency.Kind == DependencyKind.Automatic
                && target.Dependencies.DependenciesOf(dependency.DependsOn).Any(other => other.DependsOn.Equals(dependency.Dependent));

            // What comes from the parent changes with it, and can only be different after.
            var isCopy = target.ParentOf(dependency.Dependent) is not null && dependency.DependsOn.Equals(target.Find(dependency.Dependent)?.ImpliedBy);
            var after = DroppersOf(dependency.DependsOn).Concat(isMutual || isCopy ? [] : BreakersOf(dependency.DependsOn)).ToList();
            if (after.Count == 0)
            {
                continue;
            }

            // What stays was changed so that it does not need the other one any more.
            var before = DroppersOf(dependency.Dependent).ToList();
            foreach (var place in before.Count > 0 ? before : DetachersOf(dependency.Dependent, dependency.DependsOn))
            {
                // Those of one element have their order.
                foreach (var other in after.Where(other => !_operations[other].Element.Equals(_operations[place].Element)))
                {
                    Add(place, other);
                }

                // Its statement names the types of the arguments, and one of them is about to have another name.
                if (dependency.Dependent.Signature is { Length: > 0 } && _operations[place].Kind == OperationKind.Drop && _replacements.ContainsKey(target.TopLevelOf(dependency.DependsOn)))
                {
                    Add(place, _makers[target.TopLevelOf(dependency.DependsOn)].First());
                }
            }
        }

        // A column that changes also changes those of the partitions.
        IEnumerable<int> BreakersOf(ElementId id)
        {
            var places = breakers[id];
            for (var origin = OriginOf(id); origin is not null; origin = OriginOf(origin))
            {
                places = places.Concat(breakers[origin]);
            }

            return places;
        }

        ElementId? OriginOf(ElementId id) => target.ParentOf(id) is null ? null : target.Find(id)?.ImpliedBy;

        // Once an element uses the new version, what is left to do has nothing to do with the old one.
        IEnumerable<int> DetachersOf(ElementId id, ElementId needed)
        {
            var places = _makers[id].ToList();
            var last = _replacements.ContainsKey(target.TopLevelOf(needed)) ? places.FindLastIndex(place => _operations[place].Reattaches)
                : places.FindLastIndex(place => _operations[place].Leaves.Contains(needed));
            return last < 0 ? places : places.Take(last + 1);
        }

        IEnumerable<int> DroppersOf(ElementId id)
        {
            for (var current = id; current is not null; current = target.ParentOf(current)?.Id)
            {
                if (_droppers[current].Any())
                {
                    return _droppers[current];
                }
            }

            // It goes with what it belongs to.
            return _context.Source.Find(id) is not null ? []
                : target.Dependencies.DependenciesOf(id).Where(dependency => dependency.Kind == DependencyKind.Automatic).SelectMany(dependency => DroppersOf(dependency.DependsOn));
        }
    }

    /// <summary>What the operations say themselves.</summary>
    private void AddOwnRules()
    {
        foreach (var (place, operation) in _operations.Index())
        {
            foreach (var before in operation.BreaksElements.SelectMany(id => _droppers[id]).Concat(operation.RunsAfter.SelectMany(id => _makers[id])))
            {
                Add(before, place);
            }
        }
    }

    /// <summary>A name must be free before something else takes it.</summary>
    private void AddNameRules()
    {
        var freed = _operations.Select((operation, place) => (operation, place: FreeingPlace(operation, place)))
            .SelectMany(item => (item.operation.Kind == OperationKind.Drop ? Names(_context.Target.Find(item.operation.Element), OperationKind.Drop) : []).Select(name => (name, item.place)))
            .ToLookup(item => item.name, item => item.place);
        for (var place = 0; place < _operations.Length; place++)
        {
            // A column that changes can take a name for its constraint.
            var names = Names(_context.Source.Find(_operations[place].Element), _operations[place].Kind);
            if (_operations[place].Kind == OperationKind.Alter && _context.Target.Find(_operations[place].Element) is { } current)
            {
                names = names.Except(Names(current, OperationKind.Alter));
            }

            foreach (var drop in _operations[place].Kind == OperationKind.Drop ? [] : names.SelectMany(name => freed[name]).Distinct())
            {
                Add(drop, place);
            }
        }

        // An element that is made before the old one goes has first given another name to it.
        int FreeingPlace(Operation operation, int place)
        {
            var makers = _makers[operation.Element].ToList();
            return operation.Kind == OperationKind.Drop && makers.Exists(maker => maker < place && _operations[maker].Kind == OperationKind.Create) ? makers[0] : place;
        }

        IEnumerable<(string Scope, string Name)> Names(Element? element, OperationKind operation) => (element is null ? []
            : operation == OperationKind.Alter ? DeploymentPlanner.OwnNamesOf(_kinds, element, isExclusive: false) : DeploymentPlanner.NamesOf(_kinds, element)).Select(item => item.Name);
    }

    private void Add(int before, int after, bool isPreference = false)
    {
        // The phases already order the others, and win over everything.
        if (before != after && _operations[before].Phase == _operations[after].Phase)
        {
            (isPreference ? _soft : _hard).Add((before, after));
        }
    }

    /// <summary>Takes the best operation that waits for nothing, again and again.</summary>
    /// <returns><see langword="null"/> when some wait for each other.</returns>
    private List<int>? Sort(IReadOnlyCollection<(int Before, int After)> rules, (bool, int, int, int)[] ranks)
    {
        var next = rules.ToLookup(rule => rule.Before, rule => rule.After);
        var missing = new int[_operations.Length];
        foreach (var (_, after) in rules)
        {
            missing[after]++;
        }

        var order = new List<int>(_operations.Length);
        var ready = new PriorityQueue<int, (OperationPhase, (bool, int, int, int))>();
        foreach (var place in Enumerable.Range(0, _operations.Length).Where(place => missing[place] == 0))
        {
            Enqueue(place);
        }

        while (ready.TryDequeue(out var place, out _))
        {
            order.Add(place);
            foreach (var after in next[place])
            {
                if (--missing[after] == 0)
                {
                    Enqueue(after);
                }
            }
        }

        // Every rule is inside a phase.
        return order.Count < _operations.Length ? null : order;

        void Enqueue(int place) => ready.Enqueue(place, (_operations[place].Phase, ranks[place]));
    }

    private ImmutableArray<ElementId> FindCycle()
    {
        // What waits, without what only waits for a cycle: from there, going back always ends in one.
        var before = _hard.ToLookup(rule => rule.After, rule => rule.Before);
        var waiting = Enumerable.Range(0, _operations.Length).ToHashSet();
        while (waiting.RemoveWhere(place => !before[place].Any(waiting.Contains)) > 0)
        {
        }

        var path = new List<int> { waiting.Min() };
        while (true)
        {
            var previous = before[path[^1]].Where(waiting.Contains).Min();
            var start = path.IndexOf(previous);
            if (start >= 0)
            {
                return [.. path.Skip(start).Select(place => _operations[place].Element).Distinct()];
            }

            path.Add(previous);
        }
    }
}
