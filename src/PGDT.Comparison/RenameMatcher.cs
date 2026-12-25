using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Refactoring;

namespace PGDT.Comparison;

/// <summary>
/// Finds the operations of a Refactorlog that the Target still needs. Nothing records which ones were done: an operation
/// counts when the Source has the new name and not the old one, and the Target the old one and not the new one. This is
/// what makes a log harmless when it is applied again (ADR 0003, ADR 0016).
/// </summary>
internal sealed class RenameMatcher(ElementKindRegistry kinds, Model source, ComparisonFilter filter, DiagnosticBag diagnostics)
{
    /// <summary>PGDT5003: a rename that cannot be done.</summary>
    public static readonly DiagnosticDescriptor Ambiguous = new("PGDT5003", DiagnosticSeverity.Warning);

    /// <summary>All the names that something had, the last one included.</summary>
    private sealed class Lineage(ElementId first)
    {
        public List<ElementId> Names { get; } = [first];

        public ElementId Last => Names[^1];
    }

    // By the new name: what has it in the Target, and keeps it.
    private readonly Dictionary<ElementId, ElementId> _taken = [];

    /// <summary>Renames what has to be in the Target.</summary>
    public TargetRenames Match(Refactorlog log, Model target)
    {
        diagnostics.AddRange(log.FindUnknownKinds(kinds));
        var levels = log.Operations.Where(operation => LevelOf(operation.From.Kind) is not null).ToLookup(operation => LevelOf(operation.From.Kind)!.Value);
        while (true)
        {
            var problems = new DiagnosticBag();
            var renames = TargetRenames.None(target);

            // What contains others first: the names of the others start with its name.
            foreach (var level in levels.OrderBy(level => level.Key))
            {
                renames = Apply(renames, [.. LineagesOf(level.Key, levels[level.Key], log.Operations)], problems);
            }

            renames = FollowSequences(renames);
            var count = _taken.Count;
            FindTaken(renames);
            if (_taken.Count == count)
            {
                diagnostics.AddRange(problems.ToImmutable());
                return new RenameOrdering(kinds, renames).Order();
            }
        }
    }

    /// <summary>
    /// A name in the Target can be the one of something else, of another kind: no table can have the name of an index.
    /// </summary>
    private void FindTaken(TargetRenames renames)
    {
        if (renames.Steps.IsEmpty)
        {
            return;
        }

        var owners = new Dictionary<(string, QualifiedName), ElementId>();
        foreach (var element in renames.After.Elements.SelectMany(element => element.SelfAndDescendants()))
        {
            foreach (var name in ModelRenamer.NamesOf(kinds, element))
            {
                if (owners.TryAdd(name, element.Id) || owners[name].Equals(element.Id))
                {
                    continue;
                }

                // One of them has a new name, or is in something that has one.
                var other = owners[name];
                if (RenamedPartOf(element.Id) is { } renamed)
                {
                    _taken.TryAdd(renamed, other);
                }
                else if (RenamedPartOf(other) is { } otherRenamed)
                {
                    _taken.TryAdd(otherRenamed, element.Id);
                }
            }
        }

        ElementId? RenamedPartOf(ElementId? id)
        {
            for (; id is not null; id = renames.After.ParentOf(id)?.Id ?? OwnersOf(id, renames.After).FirstOrDefault())
            {
                if (renames.FindOldName(id) is not null)
                {
                    return id;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// A column that owns one sequence on each side owns the same one, whatever its name: the sequence of a serial column
    /// has the name that the column had when it was made. Another sequence would start again from 1.
    /// </summary>
    private TargetRenames FollowSequences(TargetRenames renames)
    {
        foreach (var wanted in source.Elements.Where(element => element.Provider is null && CanFollow(element.Id)))
        {
            if (OwnerOf(source, wanted.Id) is { } owner && renames.After.Find(owner) is not null
                && OwnedBy(source, owner, wanted.Id.Kind) is [_] && OwnedBy(renames.After, owner, wanted.Id.Kind) is [var current]
                && !Exists(renames.After, wanted.Id) && !Exists(source, current) && IsCompared(wanted.Id, current, renames.After)
                && RefactorOperation.KindOf(current, wanted.Id) == RefactorOperationKind.Rename)
            {
                renames = renames.Then(kinds, current, wanted.Id);
            }
        }

        return renames;

        bool CanFollow(ElementId id) => id.Name.Parts.Length == 2 && kinds.FindRenamer(id.Kind) is not null && !_taken.ContainsKey(id);

        // Only what belongs to one part of something else: a column.
        ElementId? OwnerOf(Model model, ElementId id) => model.Dependencies.DependenciesOf(id)
            .Where(dependency => dependency.Kind == DependencyKind.Automatic && model.ParentOf(dependency.DependsOn) is not null).Select(dependency => dependency.DependsOn).FirstOrDefault();

        ImmutableArray<ElementId> OwnedBy(Model model, ElementId owner, string kind) => [.. model.Dependencies.DependentsOf(owner)
            .Where(dependency => dependency.Kind == DependencyKind.Automatic && dependency.Dependent.Kind == kind && model.ParentOf(dependency.Dependent) is null)
            .Select(dependency => dependency.Dependent).Distinct()];
    }

    private int? LevelOf(string kind) => kinds.FindRenamer(kind) is { } renamer ? renamer.IsNamespace ? 0 : kinds.DepthOf(kind) + 1
        : kinds.FindPart(kind) is not null ? kinds.DepthOf(kind) + 1
        : null;

    /// <summary>Follows the names of each thing: A to B, then B to C, is A to C.</summary>
    private List<Lineage> LineagesOf(int level, IEnumerable<RefactorOperation> operations, ImmutableArray<RefactorOperation> all)
    {
        var lineages = new List<Lineage>();
        var current = new Dictionary<ElementId, Lineage>();
        foreach (var operation in operations)
        {
            // Later operations have given other names to what contains it.
            var later = all.Skip(all.IndexOf(operation) + 1).Where(other => LevelOf(other.From.Kind) < level).ToList();
            var (from, to) = (later.Aggregate(operation.From, Follow), later.Aggregate(operation.To, Follow));
            if (!current.Remove(from, out var lineage))
            {
                lineages.Add(lineage = new(from));
            }

            lineage.Names.Add(to);
            current[to] = lineage;
        }

        // When two things had the same last name, the last one kept it.
        return [.. lineages.Where(lineage => current.GetValueOrDefault(lineage.Last) == lineage)];
    }

    private ElementId Follow(ElementId id, RefactorOperation container)
    {
        var (parts, from) = (id.Name.Parts, container.From.Name.Parts);
        var isInside = parts.Length > from.Length && parts[..from.Length].SequenceEqual(from)
            && (kinds.FindRenamer(container.From.Kind)!.IsNamespace || CanContain(container.From.Kind, id.Kind));
        return isInside ? id.Rebase(container.From, container.To) : id;
    }

    private bool CanContain(string container, string kind) => kinds.OwnerOf(new(kind, new("a", "b", "c"))) is { } owner ? owner.Kind == container || CanContain(container, owner.Kind)
        : kinds.Contains(kind) && kinds.Get(kind).ParentKinds.Any(parent => parent == container || CanContain(container, parent));

    private TargetRenames Apply(TargetRenames renames, List<Lineage> lineages, DiagnosticBag problems)
    {
        // By the new name: what gets it.
        var chosen = new Dictionary<ElementId, ElementId>();
        foreach (var lineage in lineages)
        {
            var old = lineage.Names.SkipLast(1).Reverse().FirstOrDefault(name => !name.Equals(lineage.Last) && Exists(renames.After, name));
            if (old is not null && !_taken.ContainsKey(lineage.Last) && Exists(source, lineage.Last) && IsCompared(lineage.Last, old, renames.After))
            {
                chosen[lineage.Last] = old;
            }
        }

        // One name can be free only because something else leaves it, and an old name can be there again because something
        // else gets it. Each time that one of them does not count, the others can change.
        while (chosen.Where(pair => !IsPossible(pair.Key, pair.Value)).Select(pair => pair.Key).ToList() is { Count: > 0 } impossible || (impossible = FindReused()).Count > 0)
        {
            foreach (var to in impossible)
            {
                chosen.Remove(to);
            }
        }

        foreach (var lineage in lineages)
        {
            Report(renames.After, lineage, chosen, problems);
        }

        return Order(chosen, renames.After).Aggregate(renames, Rename);

        // Two things had one name, one after the other. The one in the Target is the first: if it were the second, the
        // first would already have its new name.
        List<ElementId> FindReused()
        {
            var isUsed = new HashSet<ElementId>();
            return [.. lineages.Where(lineage => chosen.TryGetValue(lineage.Last, out var old) && !isUsed.Add(old)).Select(lineage => lineage.Last)];
        }

        bool IsPossible(ElementId to, ElementId from) =>
            (!Exists(source, from) || chosen.ContainsKey(from)) && (!Exists(renames.After, to) || chosen.ContainsValue(to)) && !IsCycle(chosen, to)
            && CanChange(to, from, renames.After, chosen);
    }

    /// <summary>When things only exchange their names, both sides have them all: nobody knows whether it is done.</summary>
    private static bool IsCycle(Dictionary<ElementId, ElementId> chosen, ElementId to)
    {
        var name = to;
        while (chosen.TryGetValue(name, out var from))
        {
            if (from.Equals(to))
            {
                return true;
            }

            name = from;
        }

        return false;
    }

    /// <summary>Whether the comparison sees both.</summary>
    private bool IsCompared(ElementId to, ElementId from, Model target)
    {
        var (wanted, current) = (kinds.OwnerOf(to) ?? to, kinds.OwnerOf(from) ?? from);
        return source.Find(wanted) is { Provider: null } && target.Find(current) is { Provider: null }
            && filter.Includes(source.TopLevelOf(wanted)) && filter.Includes(target.TopLevelOf(current));
    }

    /// <summary>Whether PostgreSQL can do it: another name in the same place, or another schema.</summary>
    private bool CanChange(ElementId to, ElementId from, Model target, Dictionary<ElementId, ElementId> chosen)
    {
        if (from.Name.Parts.Length != to.Name.Parts.Length)
        {
            return false;
        }

        if (from.Name.Parts[..^1].SequenceEqual(to.Name.Parts[..^1]))
        {
            return true;
        }

        return from.Name.Parts.Length == 2 && kinds.FindRenamer(from.Kind) is { } renamer
            && (renamer.CanMove(target.Find(from)!) || OwnersOf(from, target).Any(owner => chosen.Any(pair => pair.Value.Equals(owner) && pair.Key.Name.Parts[0] == to.Name.Parts[0])));
    }

    /// <summary>What takes an element with it when it goes to another schema.</summary>
    private static IEnumerable<ElementId> OwnersOf(ElementId id, Model target) => target.Dependencies.DependenciesOf(id)
        .Where(dependency => dependency.Kind == DependencyKind.Automatic && target.Find(dependency.DependsOn) is not null)
        .Select(dependency => target.TopLevelOf(dependency.DependsOn));

    private void Report(Model target, Lineage lineage, Dictionary<ElementId, ElementId> chosen, DiagnosticBag problems)
    {
        if (chosen.ContainsKey(lineage.Last) || !Exists(source, lineage.Last)
            || lineage.Names.SkipLast(1).Reverse().FirstOrDefault(name => !name.Equals(lineage.Last) && Exists(target, name) && !chosen.ContainsValue(name)) is not { } old
            || !IsCompared(lineage.Last, old, target))
        {
            return;
        }

        Message? reason = _taken.TryGetValue(lineage.Last, out var taken) ? ComparisonMessages.RenameTaken(taken) : (Exists(source, old), Exists(target, lineage.Last)) switch
        {
            (false, true) => ComparisonMessages.RenameBothInTarget(),
            (true, false) => ComparisonMessages.RenameBothInSource(),
            (false, false) when !CanChange(lineage.Last, old, target, chosen) => ComparisonMessages.RenameCannotMove(),
            _ => null,
        };
        if (reason is not null)
        {
            problems.Add(new(Ambiguous, null, ComparisonMessages.PGDT5003(old, lineage.Last, reason)));
        }
    }

    /// <summary>What goes to a name that is free, and what takes others with it before them.</summary>
    private static IEnumerable<(ElementId From, ElementId To)> Order(Dictionary<ElementId, ElementId> chosen, Model target)
    {
        var waiting = new SortedDictionary<ElementId, ElementId>(chosen);
        while (waiting.Count > 0)
        {
            var (to, from) = waiting.Where(pair => !waiting.ContainsValue(pair.Key))
                .OrderBy(pair => OwnersOf(pair.Value, target).Any(waiting.ContainsValue)).First();
            waiting.Remove(to);
            yield return (from, to);
        }
    }

    private TargetRenames Rename(TargetRenames renames, (ElementId From, ElementId To) names)
    {
        var (from, to) = names;
        if (!Exists(renames.After, from))
        {
            // It went to the other schema with what it belongs to, but its name can be another one too.
            from = from.Name.Parts.Length == 2 ? new(from.Kind, new(to.Name.Parts[0], from.Name.Name), from.Signature) : from;
            if (from.Equals(to) || !Exists(renames.After, from))
            {
                return renames;
            }
        }

        // Another schema and another name are two operations: the order comes later.
        return renames.Then(kinds, from, to);
    }

    private bool Exists(Model model, ElementId id) => kinds.OwnerOf(id) is { } owner
        ? model.Find(owner) is { } element && kinds.FindPart(id.Kind)!.GetPartNames(element).Contains(id.Name.Name)
        : model.Find(id) is not null;
}
