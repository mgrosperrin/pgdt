using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Refactoring;

namespace PGDT.Comparison;

/// <summary>Which Differences to deploy, by their ids.</summary>
/// <param name="Include">Only these ones, and what they need. All of them when it is empty.</param>
/// <param name="Exclude">Never these ones, nor what needs them.</param>
public sealed record DifferenceSelection(ImmutableArray<string> Include, ImmutableArray<string> Exclude)
{
    /// <summary>PGDT5006: an id that no Difference has.</summary>
    public static readonly DiagnosticDescriptor UnknownDifference = new("PGDT5006", DiagnosticSeverity.Error);

    /// <summary>PGDT5007: a Difference that nobody chose, but that another one needs.</summary>
    public static readonly DiagnosticDescriptor AddedDifference = new("PGDT5007", DiagnosticSeverity.Info);

    /// <summary>PGDT5008: a chosen Difference that needs an excluded one.</summary>
    public static readonly DiagnosticDescriptor LeftOutDifference = new("PGDT5008", DiagnosticSeverity.Warning);

    // Their values are large, and each one is there once.
    private static readonly IEqualityComparer<ReportedDifference> SameObject = EqualityComparer<ReportedDifference>.Create(ReferenceEquals, RuntimeHelpers.GetHashCode);

    /// <summary>Everything.</summary>
    public static DifferenceSelection All { get; } = new([], []);

    /// <summary>Whether nothing is chosen, so that everything is.</summary>
    public bool IsAll => Include.IsEmpty && Exclude.IsEmpty;

    /// <summary>Keeps some Differences of a comparison.</summary>
    /// <param name="kinds">The element kinds of both sides.</param>
    /// <param name="comparison">The whole comparison.</param>
    /// <param name="postgresVersion">The PostgreSQL major version of the Target.</param>
    /// <returns>A comparison whose Source is the Target with these Differences only: a planner can use it as any other.</returns>
    public SelectionResult Apply(ElementKindRegistry kinds, ModelComparison comparison, int postgresVersion)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(comparison);
        if (IsAll)
        {
            return new(comparison, [], [], []);
        }

        var byId = comparison.Differences.ToDictionary(item => item.Id);
        var parts = comparison.Differences.SelectMany(item => PartsOf(item).Select(part => (Part: part, Whole: item))).ToLookup(pair => pair.Part.Id, pair => pair.Whole);
        ImmutableArray<Diagnostic> unknown = [.. Include.Concat(Exclude).Distinct().Where(id => !byId.ContainsKey(id)).Select(id => new Diagnostic(UnknownDifference, null,
            parts[id].FirstOrDefault() is { } whole ? ComparisonMessages.PGDT5006(id, ComparisonMessages.SelectionPart(kinds.Get(whole.Difference.Id.Kind).DisplayName, whole.Difference.Id, whole.Id)) : ComparisonMessages.PGDT5006(id, ComparisonMessages.SelectionUnknown())))];
        return unknown.IsEmpty
            ? new Selector(kinds, comparison, postgresVersion).Select(Find(Include), Find(Exclude))
            : new(comparison, [], [], unknown);

        HashSet<ReportedDifference> Find(ImmutableArray<string> ids) => new(ids.Select(id => byId[id]), SameObject);

        static IEnumerable<ReportedDifference> PartsOf(ReportedDifference item) => item.Children.SelectMany(child => PartsOf(child).Prepend(child));
    }

    /// <summary>What a Difference does to one element.</summary>
    /// <param name="Owner">The Difference of the top-level element.</param>
    /// <param name="Kind">What happens to this element.</param>
    /// <param name="IsStructural">Whether others can notice: not only a comment, an owner or privileges change.</param>
    private sealed record Change(ReportedDifference Owner, DifferenceKind Kind, bool IsStructural);

    /// <summary>What a change does to the Target while it runs.</summary>
    /// <param name="Broken">What cannot change while something needs it.</param>
    /// <param name="Dropped">What goes away, even if it comes back.</param>
    /// <param name="After">What must change before it.</param>
    private sealed record Effects(HashSet<ElementId> Broken, HashSet<ElementId> Dropped, ImmutableArray<ElementId> After);

    private sealed class Selector
    {
        private readonly ElementKindRegistry _kinds;
        private readonly ModelComparison _comparison;
        private readonly PlanningContext _planning;
        private readonly Dictionary<ReportedDifference, Effects> _effects = new(SameObject);
        private readonly ILookup<ElementId, ReportedDifference> _growing;
        private readonly Dictionary<ElementId, Change> _changes = [];
        private readonly ILookup<ReportedDifference, ElementId> _changed;
        private readonly ILookup<ElementId, ElementId> _implied;
        private readonly Dictionary<(string, QualifiedName, string?), ElementId> _oldNames;
        private readonly Dictionary<(string, QualifiedName, string?), ElementId> _newNames;
        private readonly HashSet<ElementId> _renamed;
        private readonly ImmutableArray<ReportedDifference> _renames;
        private readonly Dictionary<ReportedDifference, ImmutableArray<ReportedDifference>> _needs = new(SameObject);

        public Selector(ElementKindRegistry kinds, ModelComparison comparison, int postgresVersion)
        {
            (_kinds, _comparison, _planning) = (kinds, comparison, new(kinds, comparison.Context, postgresVersion));
            foreach (var item in comparison.Differences)
            {
                Read(item, item.Difference);
            }

            _changed = _changes.ToLookup(pair => pair.Value.Owner, pair => pair.Key, SameObject);
            _implied = Source.Elements.Concat(Target.Elements).SelectMany(element => element.SelfAndDescendants()).Where(element => element.ImpliedBy is not null)
                .Select(element => (element.ImpliedBy, element.Id)).Distinct().ToLookup(pair => pair.ImpliedBy!, pair => pair.Id);
            _growing = FindGrowing().Distinct().ToLookup(pair => pair.User, pair => pair.Type);
            (_oldNames, _newNames) = (NamesIn(Target), NamesIn(Source));
            _renames = [.. comparison.Differences.Where(item => HasRenames(item.Difference))];
            _renamed = [.. Renames.After.Elements.SelectMany(element => element.SelfAndDescendants()).Select(element => element.Id).Where(id => !Renames.ToDatabase(id).Equals(id))
                .Concat(Renames.Renamed.Select(pair => kinds.OwnerOf(pair.New) ?? pair.New))];

            Dictionary<(string, QualifiedName, string?), ElementId> NamesIn(Model model) =>
                model.Elements.SelectMany(element => element.SelfAndDescendants()).SelectMany(element => ModelRenamer.NamesOf(kinds, element).Select(name => (Name: name, element.Id)))
                    .DistinctBy(pair => pair.Name).ToDictionary(pair => pair.Name, pair => pair.Id);
        }

        private Model Source => _comparison.Context.Source;

        private Model Target => _comparison.Context.Target;

        private TargetRenames Renames => _comparison.Context.Renames;

        public SelectionResult Select(HashSet<ReportedDifference> include, HashSet<ReportedDifference> exclude)
        {
            // What needs something excluded, and so on.
            var left = new Dictionary<ReportedDifference, ReportedDifference>(SameObject);
            var wanted = include.Count == 0 ? new(_comparison.Differences, SameObject) : include;
            bool isFinished;
            do
            {
                isFinished = true;
                foreach (var item in Complete(Asked()).Keys.OrderBy(item => item.Difference.Id))
                {
                    if (!exclude.Contains(item) && !left.ContainsKey(item) && NeedsOf(item).FirstOrDefault(needed => exclude.Contains(needed) || left.ContainsKey(needed)) is { } missing)
                    {
                        left.Add(item, missing);
                        isFinished = false;
                    }
                }
            }
            while (!isFinished);

            var chosen = Complete(Asked());
            ImmutableArray<SelectedDifference> added = [.. chosen.Where(pair => pair.Value is not null)
                .Select(pair => new SelectedDifference(pair.Key, ComparisonMessages.PGDT5007(KindOf(pair.Key), pair.Key.Difference.Id, KindOf(pair.Value!), pair.Value!.Difference.Id))).OrderBy(item => item.Difference.Difference.Id)];
            ImmutableArray<SelectedDifference> leftOut = [.. left.Where(pair => wanted.Contains(pair.Key))
                .Select(pair => new SelectedDifference(pair.Key, ComparisonMessages.PGDT5008(KindOf(pair.Key), pair.Key.Difference.Id, KindOf(pair.Value), pair.Value.Difference.Id))).OrderBy(item => item.Difference.Difference.Id)];
            return new(Reduce(new(chosen.Keys, SameObject), isPartial: include.Count > 0), added, leftOut,
            [
                .. added.Select(item => new Diagnostic(AddedDifference, null, item.Reason)),
                .. leftOut.Select(item => new Diagnostic(LeftOutDifference, null, item.Reason)),
            ]);

            Message KindOf(ReportedDifference item) => _kinds.Get(item.Difference.Id.Kind).DisplayName;

            IEnumerable<ReportedDifference> Asked() => wanted.Where(item => !exclude.Contains(item) && !left.ContainsKey(item));
        }

        /// <summary>Some Differences with all that they need, and for each addition what needs it.</summary>
        private Dictionary<ReportedDifference, ReportedDifference?> Complete(IEnumerable<ReportedDifference> items)
        {
            var result = items.ToDictionary(item => item, _ => (ReportedDifference?)null, SameObject);
            var waiting = new Queue<ReportedDifference>(result.Keys.OrderBy(item => item.Difference.Id));
            while (waiting.TryDequeue(out var item))
            {
                foreach (var needed in NeedsOf(item).Where(needed => result.TryAdd(needed, item)))
                {
                    waiting.Enqueue(needed);
                }
            }

            return result;
        }

        private ImmutableArray<ReportedDifference> NeedsOf(ReportedDifference item)
        {
            if (!_needs.TryGetValue(item, out var needs))
            {
                _needs.Add(item, needs = [.. FindNeeds(item).Where(needed => !ReferenceEquals(needed, item)).Distinct(SameObject).OrderBy(needed => needed.Difference.Id)]);
            }

            return needs;
        }

        private IEnumerable<ReportedDifference> FindNeeds(ReportedDifference item)
        {
            // A refactorlog only knows the names before and after all of them.
            var hasOldName = HasRenames(item.Difference);
            foreach (var id in _changed[item])
            {
                var change = _changes[id];
                hasOldName |= _renamed.Contains(id) || Source.Dependencies.DependenciesOf(id).Concat(Target.Dependencies.DependenciesOf(id)).Any(dependency => _renamed.Contains(dependency.DependsOn));
                if (!change.IsStructural)
                {
                    continue;
                }

                if (change.Kind != DifferenceKind.Drop)
                {
                    foreach (var dependency in Source.Dependencies.DependenciesOf(id))
                    {
                        // A body that mentions what does not exist can be created, but not run.
                        if (FindOrigin(dependency.DependsOn) is { } origin && _changes[origin] is var needed && (needed.Kind == DifferenceKind.Create
                            || (dependency.Kind != DependencyKind.Soft && (needed.IsStructural || HasOtherParts(id, origin, needed)))))
                        {
                            yield return needed.Owner;
                        }
                    }

                    foreach (var type in _growing[id])
                    {
                        yield return type;
                    }
                }

                // One leaves the name, and the other one takes it.
                if (change.Kind != DifferenceKind.Alter)
                {
                    var (own, others) = change.Kind == DifferenceKind.Create ? (Source, _oldNames) : (Target, _newNames);
                    foreach (var name in ModelRenamer.NamesOf(_kinds, own.Find(id)!))
                    {
                        if (others.GetValueOrDefault(name) is { } other && _changes.GetValueOrDefault(other) is { } replaced)
                        {
                            yield return replaced.Owner;
                        }
                    }
                }

                if (change.Kind == DifferenceKind.Create && Source.ParentOf(id)?.Id is { } parent)
                {
                    foreach (var origin in FindOrigins(id, parent))
                    {
                        yield return origin;
                    }
                }

                if (change.Kind != DifferenceKind.Create)
                {
                    // What stays is created again as it was, if something breaks it. A foreign key cannot be, without its key.
                    var isBroken = change.Kind == DifferenceKind.Drop || EffectsOf(change.Owner).Broken.Contains(id);
                    foreach (var user in isBroken ? WithCopies(id).SelectMany(Target.Dependencies.DependentsOf).Where(dependency => dependency.Kind != DependencyKind.Soft).Select(dependency => dependency.Dependent) : [])
                    {
                        if (_changes.GetValueOrDefault(user) is { IsStructural: true } dependent && (change.Kind == DifferenceKind.Drop || IsReplacedPart(user, dependent)))
                        {
                            yield return dependent.Owner;
                        }
                    }
                }

                // A partition has the columns of its table.
                foreach (var other in _implied[id].Concat([(Source.Find(id) ?? Target.Find(id))?.ImpliedBy, Target.Find(id)?.ImpliedBy]).OfType<ElementId>())
                {
                    if (_changes.GetValueOrDefault(other) is { IsStructural: true } copy)
                    {
                        yield return copy.Owner;
                    }
                }
            }

            foreach (var first in EffectsOf(item).After)
            {
                if (_changes.GetValueOrDefault(first) is { IsStructural: true } other)
                {
                    yield return other.Owner;
                }
            }

            if (hasOldName)
            {
                foreach (var rename in _renames)
                {
                    yield return rename;
                }
            }
        }

        /// <summary>What changes for an element of the Source: the element, or what gives it, such as the column of the parent table.</summary>
        private ElementId? FindOrigin(ElementId id)
        {
            for (var current = id; current is not null; current = Source.Find(current)?.ImpliedBy)
            {
                if (_changes.ContainsKey(current))
                {
                    return current;
                }
            }

            return null;
        }

        /// <summary>An element, with those that it gives to others, such as the partitions.</summary>
        private IEnumerable<ElementId> WithCopies(ElementId id) => _implied[id].SelectMany(WithCopies).Prepend(id);

        /// <summary>Whether a part of an element that stays goes away, for good or to come back different.</summary>
        private bool IsReplacedPart(ElementId id, Change change) => change.Owner.Difference is { Kind: DifferenceKind.Alter } owner && !owner.Id.Equals(id)
            && (change.Kind == DifferenceKind.Drop || (change.Kind == DifferenceKind.Alter && EffectsOf(change.Owner).Dropped.Contains(id)));

        private Effects EffectsOf(ReportedDifference item)
        {
            if (!_effects.TryGetValue(item, out var effects))
            {
                var operations = item.Difference.Kind == DifferenceKind.Alter ? _planning.Plan(item.Difference) : [];
                HashSet<ElementId> dropped = [.. operations.Where(operation => operation.Kind == OperationKind.Drop)
                    .SelectMany(operation => Target.Find(operation.Element)?.SelfAndDescendants() ?? []).Select(element => element.Id)];
                _effects.Add(item, effects = new([.. dropped, .. operations.Where(operation => operation.BreaksDependents).Select(operation => operation.Element)], dropped, [.. operations.SelectMany(operation => operation.RunsAfter)]));
            }

            return effects;
        }

        /// <summary>The types that get new parts, with all that can use them: what uses a type does not name its parts.</summary>
        private IEnumerable<(ElementId User, ReportedDifference Type)> FindGrowing()
        {
            foreach (var type in _comparison.Differences.Where(item => item.Difference.Kind == DifferenceKind.Alter && _kinds.Get(item.Difference.Id.Kind).IsUsedAsWhole && item.Difference.Children.Any(child => child.Kind == DifferenceKind.Create)))
            {
                var seen = new HashSet<ElementId> { type.Difference.Id };
                var waiting = new Queue<ElementId>(seen);
                while (waiting.TryDequeue(out var used))
                {
                    var users = Source.Dependencies.DependentsOf(used).Where(dependency => dependency.Kind != DependencyKind.Soft).Select(dependency => dependency.Dependent);
                    if (Source.ParentOf(used)?.Id is { } whole && _kinds.Get(whole.Kind).IsUsedAsWhole)
                    {
                        users = users.Append(whole);
                    }

                    foreach (var user in users.Where(seen.Add))
                    {
                        waiting.Enqueue(user);
                        yield return (user, type);
                    }
                }
            }
        }

        /// <summary>Whether something else than what an element mentions changes in a type: nothing tells which of its attributes an expression uses.</summary>
        private bool HasOtherParts(ElementId dependent, ElementId id, Change change) =>
            change.Kind == DifferenceKind.Alter && Find(change.Owner.Difference, id) is { } difference
            && difference.Children.Any(child => _changes[child.Id].IsStructural)
            && !Source.Dependencies.DependenciesOf(dependent).Any(dependency => Source.ParentOf(dependency.DependsOn)?.Id.Equals(id) == true);

        private static Difference? Find(Difference difference, ElementId id) =>
            difference.Id.Equals(id) ? difference : difference.Children.Select(child => Find(child, id)).FirstOrDefault(found => found is not null);

        /// <summary>
        /// What goes away around an element that takes its place: the partitions of a table have a copy of its triggers,
        /// and the Target does not show them.
        /// </summary>
        private IEnumerable<ReportedDifference> FindOrigins(ElementId id, ElementId parent)
        {
            var seen = new HashSet<ElementId> { parent };
            var waiting = new Queue<ElementId>(seen);
            while (waiting.TryDequeue(out var current))
            {
                foreach (var other in Target.Dependencies.DependenciesOf(current).Select(dependency => dependency.DependsOn).Where(other => other.Kind == parent.Kind && seen.Add(other)))
                {
                    waiting.Enqueue(other);
                    if (_changes.GetValueOrDefault(id.Rebase(parent, other)) is { IsStructural: true, Kind: not DifferenceKind.Create } origin)
                    {
                        yield return origin.Owner;
                    }
                }
            }
        }

        private void Read(ReportedDifference owner, Difference difference)
        {
            if (difference.Kind != DifferenceKind.Alter)
            {
                foreach (var element in (difference.Source ?? difference.Target)!.SelfAndDescendants())
                {
                    _changes[element.Id] = new(owner, difference.Kind, IsStructural: true);
                }

                return;
            }

            var own = _kinds.Get(difference.Id.Kind).Properties;
            _changes[difference.Id] = new(owner, difference.Kind, difference.HasRenames || difference.Properties.Any(property => own.Contains(property.Property)));
            foreach (var child in difference.Children)
            {
                Read(owner, child);
            }
        }

        private static bool HasRenames(Difference difference) => difference.HasRenames || difference.Children.Any(HasRenames);

        /// <summary>The comparison of the Target with what it becomes.</summary>
        private ModelComparison Reduce(HashSet<ReportedDifference> chosen, bool isPartial)
        {
            // Without any of the renames, the Target keeps its names, and nothing that is chosen uses the new ones.
            var keepsNames = !_renames.IsEmpty && !_renames.Any(chosen.Contains);
            var renames = keepsNames ? TargetRenames.None(Renames.Before) : Renames;
            var elements = new List<Element>();
            var fromSource = new HashSet<ElementId>();
            var fromTarget = new HashSet<ElementId>();
            var unsure = isPartial ? _comparison.Unverifiable.Select(item => Source.TopLevelOf(item.Element)).ToHashSet() : [];
            foreach (var current in renames.After.Elements)
            {
                var id = keepsNames ? Renames.FromDatabase(_kinds, current.Id) : current.Id;
                var change = _changes.GetValueOrDefault(id);
                var wanted = Source.Find(id);
                if (change is null ? !unsure.Contains(id) && !(keepsNames && HasNewName(id)) : chosen.Contains(change.Owner))
                {
                    if (wanted is not null)
                    {
                        elements.Add(wanted);
                        fromSource.Add(id);
                    }
                }
                else
                {
                    elements.Add(current);
                    fromTarget.Add(current.Id);
                }
            }

            foreach (var element in Source.Elements.Where(element => Target.Find(element.Id) is null))
            {
                if (_changes.GetValueOrDefault(element.Id) is { } change ? chosen.Contains(change.Owner) : IsBrought(element))
                {
                    elements.Add(element);
                    fromSource.Add(element.Id);
                }
            }

            var model = Model.Create(elements,
            [
                .. Source.Dependencies.Dependencies.Where(dependency => fromSource.Contains(Source.TopLevelOf(dependency.Dependent))),
                .. renames.After.Dependencies.Dependencies.Where(dependency => fromTarget.Contains(renames.After.TopLevelOf(dependency.Dependent))),
            ]);
            return _comparison with
            {
                Differences = [.. _comparison.Differences.Where(chosen.Contains)],
                Unverifiable = [.. _comparison.Unverifiable.Where(item => _changes.GetValueOrDefault(Source.TopLevelOf(item.Element)) is { } change ? chosen.Contains(change.Owner) : !isPartial && !keepsNames)],
                Context = _comparison.Context.With(model, renames),
            };

            // What comes with something that is not created does not come.
            bool IsBrought(Element element)
            {
                for (var origin = element.ImpliedBy; origin is not null; origin = Source.Find(origin)?.ImpliedBy)
                {
                    if (_changes.GetValueOrDefault(origin) is { } change)
                    {
                        return chosen.Contains(change.Owner);
                    }
                }

                return true;
            }
        }

        private bool HasNewName(ElementId id) => Source.Find(id) is not { } element
            || element.SelfAndDescendants().Any(part => _renamed.Contains(part.Id) || Source.Dependencies.DependenciesOf(part.Id).Any(dependency => _renamed.Contains(dependency.DependsOn)));
    }
}

/// <summary>A Difference that a selection adds or leaves out by itself.</summary>
/// <param name="Difference">The Difference.</param>
/// <param name="Reason">Why, for people.</param>
public sealed record SelectedDifference(ReportedDifference Difference, Message Reason);

/// <summary>What a <see cref="DifferenceSelection"/> gives.</summary>
/// <param name="Comparison">What to deploy.</param>
/// <param name="Added">What nobody chose, but that something chosen needs.</param>
/// <param name="LeftOut">What was chosen, but needs something excluded.</param>
/// <param name="Diagnostics">The same for people, or the ids that nothing has.</param>
public sealed record SelectionResult(
    ModelComparison Comparison, ImmutableArray<SelectedDifference> Added, ImmutableArray<SelectedDifference> LeftOut, ImmutableArray<Diagnostic> Diagnostics);
