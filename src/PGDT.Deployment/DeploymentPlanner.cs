using System.Collections.Immutable;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;

namespace PGDT.Deployment;

/// <summary>Turns a comparison into ordered operations.</summary>
/// <remarks>
/// Element kinds say how to change one element. This decides which Differences count, which other elements have to be
/// dropped and created again because of them, and the order of everything (docs/agents/deployment.md).
/// </remarks>
public static class DeploymentPlanner
{
    /// <summary>Makes a plan.</summary>
    /// <param name="kinds">The element kinds of both sides.</param>
    /// <param name="comparison">What to deploy, with its options.</param>
    /// <param name="postgresVersion">The major version of the Target.</param>
    /// <param name="sourceVersion">The major version that the Source is for, when it is known.</param>
    public static DeploymentPlan Plan(ElementKindRegistry kinds, ModelComparison comparison, int postgresVersion, int? sourceVersion = null)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(comparison);
        return new Planning(kinds, comparison, postgresVersion).Plan(sourceVersion);
    }

    private sealed class Planning
    {
        private readonly ElementKindRegistry _kinds;
        private readonly ModelComparison _comparison;
        private readonly PlanningContext _context;
        private readonly ComparisonFilter _filter;
        private readonly DiagnosticBag _diagnostics = new();
        private readonly HashSet<UnverifiableProperty> _setAgain;
        private ImmutableArray<ReportedDifference> _kept;

        // By the id of the Difference: what is planned so far.
        private readonly SortedDictionary<ElementId, Difference> _differences = [];
        private readonly Dictionary<ElementId, ImmutableArray<Operation>> _operations = [];

        // From the name that an element has in operations to the one it has in the Target.
        private readonly Dictionary<ElementId, ElementId> _targetIds = [];

        public Planning(ElementKindRegistry kinds, ModelComparison comparison, int postgresVersion)
        {
            (_kinds, _comparison) = (kinds, comparison);
            _context = new(kinds, comparison.Context, postgresVersion);
            _filter = new(kinds, comparison.Context.Options);
            var drops = comparison.Context.Options.Get(DeploymentOptions.DropObjectsNotInSource);
            _kept = drops ? [] : [.. comparison.Differences.Where(item => item.Difference.Kind == DifferenceKind.Drop)];
            foreach (var item in comparison.Differences.Where(item => drops || item.Difference.Kind != DifferenceKind.Drop))
            {
                Set(item.Difference);
            }

            foreach (var element in Target.Elements.SelectMany(element => element.SelfAndDescendants()))
            {
                _targetIds.TryAdd(_context.ToSource(element.Id), element.Id);
            }

            _setAgain = comparison.Context.Options.Get(DeploymentOptions.OnUnverifiable) == UnverifiableAction.Warn
                ? [.. comparison.Unverifiable.Where(item => kinds.PartsOf(item.Element.Kind).OfType<IElementPlanner>().Any(part => part.Properties.Contains(item.Property.Property) && part.CanSetAgain(item.Property.Property)))]
                : [];
            foreach (var item in _setAgain)
            {
                Change(item.Element, known => known with { Properties = known.Properties.Add(item.Property) });
            }
        }

        private Model Source => _context.Source;

        private Model Target => _context.Target;

        public DeploymentPlan Plan(int? sourceVersion)
        {
            if (sourceVersion > _context.PostgresVersion)
            {
                _diagnostics.Add(new(DeploymentPlan.OlderServer, null, DeploymentMessages.PGDT4007(sourceVersion.Value, _context.PostgresVersion)));
            }

            RecreateDependents();
            ForgetCarried();
            CheckNames();
            CheckUnverifiable();
            var ordering = new OperationOrdering(_kinds, _context, [.. _operations.OrderBy(item => item.Key).SelectMany(item => item.Value)], ToTarget);
            var operations = Join(ordering.Order(out var cycle), ordering.Replaced);
            if (!cycle.IsEmpty)
            {
                _diagnostics.Add(new(DeploymentPlan.NoOrder, null, DeploymentMessages.PGDT4004(string.Join(", ", cycle.Select(id => id.ToDisplay())))));
            }

            _diagnostics.AddRange(operations.Select(operation => operation.Refusal).OfType<Diagnostic>());
            _diagnostics.AddRange(operations.Where(operation => operation.DataLoss is not null)
                .Select(operation => new Diagnostic(DeploymentPlan.PossibleDataLoss, null, DeploymentMessages.PGDT4001(operation.Description, operation.DataLoss!))));
            return new(operations, _kept, _comparison, _diagnostics.ToImmutable());
        }

        /// <summary>
        /// When a replacement stops in the middle, nothing tells the next deployment that the two versions are the same
        /// element. So it happens in one transaction, with all that is between its first and its last operation.
        /// </summary>
        private static ImmutableArray<Operation> Join(ImmutableArray<Operation> operations, IEnumerable<ElementId> replaced)
        {
            var result = operations.ToBuilder();
            foreach (var id in replaced)
            {
                var places = Enumerable.Range(0, operations.Length).Where(place => operations[place].Element.Equals(id)).ToList();
                for (var place = places[0]; place < places[^1]; place++)
                {
                    result[place] = result[place] with { JoinsNext = true };
                }
            }

            return result.ToImmutable();
        }

        private void Set(Difference difference)
        {
            _differences[difference.Id] = difference;
            _operations[difference.Id] = _context.Plan(difference);
        }

        private ElementId? ToTarget(ElementId id) => _targetIds.GetValueOrDefault(id) ?? Target.Find(id)?.Id;

        /// <summary>
        /// PostgreSQL refuses to drop what something else needs. What stays is then dropped before and created again
        /// after, as well as what needs it, and so on.
        /// </summary>
        private void RecreateDependents()
        {
            var recreated = new HashSet<ElementId>();
            var separated = new HashSet<ElementId>();
            var reattached = new HashSet<(ElementId, ElementId)>();
            var reported = new HashSet<ElementId>();
            bool hasChanged;
            do
            {
                hasChanged = false;
                var operations = _operations.OrderBy(item => item.Key).SelectMany(item => item.Value).ToList();
                var changed = operations.Select(operation => operation.Element).ToHashSet();
                var dropped = DroppedBy(operations);
                AddCarried(dropped);

                // What belongs to an element goes with it, and does not mind a change.
                var carried = new HashSet<(ElementId, ElementId)>(Target.Dependencies.Dependencies
                    .Where(dependency => dependency.Kind == DependencyKind.Automatic).Select(dependency => (dependency.Dependent, dependency.DependsOn)));
                var broken = operations.Where(operation => operation.BreaksDependents).Select(operation => ToTarget(operation.Element)).OfType<ElementId>()
                    .Concat(dropped).Distinct()

                    // What is around says more than its parts.
                    .OrderBy(id => id.Name.Parts.Length).ThenBy(id => id);
                foreach (var needed in broken)
                {
                    foreach (var dependent in Target.Dependencies.DependentsOf(needed)
                        .Where(dependency => dependency.Kind != DependencyKind.Soft).Select(dependency => dependency.Dependent).Distinct())
                    {
                        if (dropped.Contains(dependent) || (carried.Contains((dependent, needed)) && !dropped.Contains(needed)) || Target.Find(dependent) is not { } current || IsPartOf(dependent, needed) || reported.Contains(dependent))
                        {
                            continue;
                        }

                        var id = _context.ToSource(dependent);
                        var wanted = Source.Find(id);
                        if (wanted is not null && changed.Contains(id) && !Needs(id, needed))
                        {
                            // Its own change is enough, if it comes first.
                            continue;
                        }

                        if (wanted is { Provider: null } && _filter.Includes(Source.TopLevelOf(id)) && IsReplacedBeside(needed) && ReattachedOf(current, needed) is { IsEmpty: false } properties)
                        {
                            // It goes from the old one to the new one, with its data.
                            if (reattached.Add((dependent, needed)))
                            {
                                SetAgain(current, wanted, properties);
                                hasChanged = true;
                            }

                            continue;
                        }

                        if (wanted is not null && carried.Contains((dependent, needed)))
                        {
                            // It stays, but would go with what it belongs to.
                            if (separated.Add(dependent))
                            {
                                Separate(current, wanted, needed);
                                hasChanged = true;
                            }

                            continue;
                        }

                        if (wanted is null || wanted.Provider is not null || !_filter.Includes(Source.TopLevelOf(id)) || !recreated.Add(dependent))
                        {
                            reported.Add(dependent);
                            _diagnostics.Add(new(DeploymentPlan.StillNeeded, null, DeploymentMessages.PGDT4003(DisplayName(needed), needed, DisplayName(dependent), dependent)));
                            continue;
                        }

                        Recreate(current, wanted, DeploymentMessages.ReasonDependent(DisplayName(needed), needed));
                        hasChanged = true;
                    }

                    if (hasChanged)
                    {
                        // What is dropped is not the same any more.
                        break;
                    }
                }
            }
            while (hasChanged);
        }

        /// <summary>
        /// PostgreSQL drops by itself what belongs to an element that goes, such as the sequence of a <c>serial</c> column.
        /// Nothing can drop it again, nor keep it.
        /// </summary>
        private void ForgetCarried()
        {
            var dropped = DroppedBy(_operations.Values.SelectMany(operations => operations));
            var carried = AddCarried(dropped);
            foreach (var id in _differences.Where(item => item.Value is { Kind: DifferenceKind.Drop, Target: { } target } && carried.Contains(target.Id)).Select(item => item.Key).ToList())
            {
                _differences.Remove(id);
                _operations.Remove(id);
            }

            _kept = _kept.RemoveAll(item => carried.Contains(item.Difference.Target!.Id));
        }

        /// <summary>The elements of the Target that some operations drop, with all that they contain.</summary>
        private HashSet<ElementId> DroppedBy(IEnumerable<Operation> operations) =>
            [.. operations.Where(operation => operation.Kind == OperationKind.Drop).Select(operation => ToTarget(operation.Element)).OfType<ElementId>()
                .SelectMany(id => Target.Find(id)!.SelfAndDescendants()).Select(element => element.Id)];

        /// <summary>Adds what PostgreSQL drops with something else, and says what was added.</summary>
        private HashSet<ElementId> AddCarried(HashSet<ElementId> dropped)
        {
            var carried = new HashSet<ElementId>();
            while (Target.Dependencies.Dependencies.Where(dependency => dependency.Kind == DependencyKind.Automatic && dropped.Contains(dependency.DependsOn)
                && !carried.Contains(dependency.Dependent) && Source.Find(_context.ToSource(dependency.Dependent)) is null).Select(dependency => dependency.Dependent).ToList() is { Count: > 0 } found)
            {
                carried.UnionWith(found);
                dropped.UnionWith(found.SelectMany(id => Target.Find(id)?.SelfAndDescendants() ?? []).Select(element => element.Id));
            }

            return carried;
        }

        /// <summary>Sets again the properties that say what an element belongs to, or creates it again when there are none.</summary>
        private void Separate(Element current, Element wanted, ElementId needed)
        {
            var target = Target.Find(needed)!;
            ImmutableArray<ElementProperty> properties = [.. _kinds.PartsOf(current.Id.Kind).SelectMany(part => part.Properties).Where(property => IsAbout(current.ValueOf(property)))];
            if (properties.IsEmpty)
            {
                Recreate(current, wanted, DeploymentMessages.ReasonDependent(DisplayName(needed), needed));
                return;
            }

            SetAgain(current, wanted, properties);

            bool IsAbout(PropertyValue? value) => value switch
            {
                PropertyValue.Reference reference => target.SelfAndDescendants().Any(element => element.Id.Equals(reference.Value)),
                PropertyValue.List list => list.Items.Any(IsAbout),
                _ => false,
            };
        }

        /// <summary>Plans properties as if they had changed.</summary>
        private void SetAgain(Element current, Element wanted, ImmutableArray<ElementProperty> properties) => Change(wanted.Id, known => known with
        {
            Properties = [.. known.Properties, .. properties.Where(property => known.Find(property) is null).Select(property => new PropertyDifference(property, wanted.ValueOf(property), current.ValueOf(property)))],
        });

        /// <summary>Whether the old version of an element is still there when the new one is made.</summary>
        private bool IsReplacedBeside(ElementId target)
        {
            var id = _context.ToSource(Target.TopLevelOf(target));
            var kinds = _operations.GetValueOrDefault(id, []).Where(operation => operation.Element.Equals(id)).Select(operation => operation.Kind).ToList();
            return kinds.IndexOf(OperationKind.Create) is >= 0 and var created && kinds.LastIndexOf(OperationKind.Drop) > created;
        }

        private ImmutableArray<ElementProperty> ReattachedOf(Element current, ElementId needed) =>
            _kinds.PartsOf(current.Id.Kind)[0] is IElementPlanner planner ? planner.GetReattached(current, Target.Find(Target.TopLevelOf(needed))!, _context) : [];

        private Message DisplayName(ElementId id) => _kinds.Get(id.Kind).DisplayName;

        private bool IsPartOf(ElementId part, ElementId whole)
        {
            for (var id = part; id is not null; id = Target.ParentOf(id)?.Id)
            {
                if (id.Equals(whole))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Whether an element of the Source still needs what is dropped or changed. The two sides do not always say it
        /// at the same level: one can know the column, and the other one only the table. It can also need something that
        /// needs it, such as a new view on a table that changes.
        /// </summary>
        private bool Needs(ElementId dependent, ElementId target)
        {
            var needed = _context.ToSource(target);
            if (Source.Find(needed) is null)
            {
                return false;
            }

            var goal = Source.TopLevelOf(needed);
            var seen = new HashSet<ElementId> { dependent };
            var next = new Queue<ElementId>(seen);
            while (next.TryDequeue(out var id))
            {
                // What can be added later, such as a foreign key, does not have to wait.
                foreach (var dependency in Source.Dependencies.DependenciesOf(id).Where(dependency => dependency.Kind != DependencyKind.Soft && (id.Equals(dependent) || !dependency.IsBreakable)))
                {
                    var top = Source.TopLevelOf(dependency.DependsOn);
                    if (top.Equals(goal))
                    {
                        return true;
                    }

                    foreach (var part in Source.Find(top)?.SelfAndDescendants().Select(element => element.Id).Where(seen.Add) ?? [])
                    {
                        next.Enqueue(part);
                    }
                }
            }

            return false;
        }

        private void Recreate(Element current, Element wanted, Message reason) => Change(wanted.Id, known => known with { Recreation = reason });

        /// <summary>Plans again the element that contains another one, with something more to change in that one.</summary>
        private void Change(ElementId changed, Func<Difference, Difference> change)
        {
            // From the element to the one that contains everything.
            var path = new Stack<ElementId>();
            for (var parent = Source.ParentOf(changed); parent is not null; parent = Source.ParentOf(parent.Id))
            {
                path.Push(parent.Id);
            }

            var top = path.TryPeek(out var first) ? first : changed;
            Set(With(_differences.GetValueOrDefault(top), top, path));

            Difference With(Difference? known, ElementId id, Stack<ElementId> path)
            {
                known ??= new(DifferenceKind.Alter, Source.Find(id), Target.Find(ToTarget(id)!), [], []);
                if (!path.TryPop(out _))
                {
                    return change(known);
                }

                var next = path.TryPeek(out var child) ? child : changed;
                var inner = With(known.Children.FirstOrDefault(item => item.Id.Equals(next)), next, path);
                return known with { Children = [.. known.Children.Where(item => !item.Id.Equals(next)).Append(inner).OrderBy(item => item.Id)] };
            }
        }

        /// <summary>A view cannot have the name of a table that stays.</summary>
        private void CheckNames()
        {
            var operations = _operations.OrderBy(item => item.Key).SelectMany(item => item.Value).ToList();
            var renamed = operations.Where(operation => operation.Kind == OperationKind.Rename).Select(operation => ToTarget(operation.Element)).OfType<ElementId>().ToHashSet();
            var gone = DroppedBy(operations);
            AddCarried(gone);
            var kept = Target.Elements.SelectMany(element => element.SelfAndDescendants())

                // The parts of an element that gets another name keep theirs.
                .Where(element => !gone.Contains(element.Id) && !renamed.Contains(element.Id)).SelectMany(element => OwnNamesOf(_kinds, element)).ToLookup(item => item.Name, item => item.Id);
            foreach (var operation in operations.Where(operation => operation.Kind is OperationKind.Create or OperationKind.Rename))
            {
                var isNew = operation.Kind == OperationKind.Create;
                var created = Source.Find(operation.Element);
                foreach (var (name, id) in created is null ? [] : isNew ? NamesOf(_kinds, created) : OwnNamesOf(_kinds, created))
                {
                    if (kept[name].FirstOrDefault(other => !other.Equals(ToTarget(id))) is { } other)
                    {
                        _diagnostics.Add(new(DeploymentPlan.NameTaken, null, DeploymentMessages.PGDT4005(id, DisplayName(id), DisplayName(other))));
                    }
                }
            }
        }

        private void CheckUnverifiable()
        {
            _diagnostics.AddRange(_comparison.Problems);
            var action = _context.Options.Get(DeploymentOptions.OnUnverifiable);
            _diagnostics.AddRange(action switch
            {
                UnverifiableAction.Ignore => [],
                // The plan has a step for them.
                UnverifiableAction.Warn when _setAgain.Count > 0 => [.. (_comparison with { Unverifiable = _comparison.Unverifiable.RemoveAll(_setAgain.Contains) }).UnverifiableDiagnostics],
                UnverifiableAction.Fail => _comparison.Unverifiable.Select(item => new Diagnostic(
                    DeploymentPlan.UnverifiableNotAllowed, null, DeploymentMessages.PGDT4006(item.Property.Property.DisplayName, item.Element))),
                _ => _comparison.UnverifiableDiagnostics,
            });
        }
    }

    /// <summary>What two elements cannot both have: the names of an element and of all that it contains.</summary>
    internal static IEnumerable<((string Scope, string Name) Name, ElementId Id)> NamesOf(ElementKindRegistry kinds, Element element) =>
        element.SelfAndDescendants().SelectMany(item => OwnNamesOf(kinds, item));

    /// <summary>The names of an element, without those of what it contains.</summary>
    /// <param name="kinds">The kinds.</param>
    /// <param name="element">The element.</param>
    /// <param name="isExclusive">Whether to leave out the names that something else can have too.</param>
    internal static IEnumerable<((string Scope, string Name) Name, ElementId Id)> OwnNamesOf(ElementKindRegistry kinds, Element element, bool isExclusive = true)
    {
        var kind = kinds.Get(element.Id.Kind);
        return kind.GetOtherNames(element).Where(name => name.IsExclusive || !isExclusive).Select(name => (Key(name.Scope, name.Name, null), element.Id))
            .Prepend((Key(kind.NameScope, element.Id.Name, element.Id.Signature), element.Id));

        static (string, string) Key(string scope, QualifiedName name, string? signature) => (scope, $"{name}({signature})");
    }
}
