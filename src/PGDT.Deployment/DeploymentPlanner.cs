using System.Collections.Immutable;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Refactoring;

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

        public Planning(ElementKindRegistry kinds, ModelComparison comparison, int postgresVersion)
        {
            (_kinds, _comparison) = (kinds, comparison);
            _context = new(kinds, comparison.Context, postgresVersion);
            _filter = new(kinds, comparison.Context.Options);
            var drops = comparison.Context.Options.Get(DeploymentOptions.DropObjectsNotInSource);
            var isKept = comparison.Differences.ToLookup(item => !drops && item.Difference.Kind == DifferenceKind.Drop && kinds.Get(item.Difference.Id.Kind).IsObject);
            _kept = [.. isKept[true]];
            foreach (var item in isKept[false])
            {
                Set(item.Difference);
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
            // All or nothing: a refactorlog only knows the names before and after, and not those of the middle.
            ImmutableArray<Operation> renames = [.. PlanRenames()];
            renames = [.. renames.Select((operation, place) => operation with { JoinsNext = place < renames.Length - 1 })];
            var early = renames.Where(operation => operation.Kind == OperationKind.Create).Select(operation => operation.Element).ToHashSet();
            var ordering = new OperationOrdering(_kinds, _context, [.. _operations.OrderBy(item => item.Key).SelectMany(item => item.Value).Where(operation => operation.Kind != OperationKind.Create || !early.Contains(operation.Element))]);
            var operations = Join(ordering.Order(out var cycle), ordering.Replaced);

            // Their order is the one of the names, and nothing else has to be ready.
            operations = operations.InsertRange(operations.Count(operation => operation.Phase < OperationPhase.Rename), renames);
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
        /// element. So it happens in one transaction, with all that is between its first and its last operation. So do the
        /// operations that protect the rows of a table (<see cref="Operation.Protects"/>).
        /// </summary>
        private static ImmutableArray<Operation> Join(ImmutableArray<Operation> operations, IEnumerable<ElementId> replaced)
        {
            var result = operations.ToBuilder();
            var all = Enumerable.Range(0, operations.Length);
            foreach (var places in replaced.Select(id => all.Where(place => operations[place].Element.Equals(id)).ToList())
                .Concat(all.Where(place => operations[place].Protects is not null).GroupBy(place => operations[place].Protects).Select(group => group.ToList())))
            {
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

        /// <summary>The operations that rename, after the creation of the schemas that they need.</summary>
        private IEnumerable<Operation> PlanRenames()
        {
            var created = new HashSet<ElementId>();
            foreach (var step in _context.Renames.Steps)
            {
                if (step.Kind == RefactorOperationKind.MoveSchema)
                {
                    foreach (var place in _operations.Values.SelectMany(operations => operations).Where(operation => operation.Kind == OperationKind.Create && operation.Element.Name.Parts is [var schema] && schema == step.To.Name.Parts[0]
                        && _kinds.FindRenamer(operation.Element.Kind)?.IsNamespace == true).ToList())
                    {
                        if (created.Add(place.Element))
                        {
                            yield return place with { Phase = OperationPhase.Rename };
                        }
                    }
                }

                foreach (var operation in _kinds.FindPart(step.From.Kind) is { } part ? [part.RenamePart(step.Element, step.From.Name.Name, step.To.Name.Name)]
                    : step.Kind == RefactorOperationKind.Rename ? _kinds.FindRenamer(step.From.Kind)!.Rename(step.Element, step.To)
                    : _kinds.FindRenamer(step.From.Kind)!.Move(step.Element, step.To))
                {
                    yield return operation with { Phase = OperationPhase.Rename };
                }
            }
        }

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

                foreach (var (operation, refused) in operations.SelectMany(operation => operation.BreaksElements.Select(id => (operation, Target.Find(id)))))
                {
                    if (refused is not null && !dropped.Contains(refused.Id) && !reported.Contains(refused.Id))
                    {
                        hasChanged |= CreateAgain(refused, operation.Element);
                    }
                }

                if (hasChanged)
                {
                    continue;
                }

                // What belongs to an element goes with it, and does not mind a change.
                var carried = new HashSet<(ElementId, ElementId)>(Target.Dependencies.Dependencies
                    .Where(dependency => dependency.Kind == DependencyKind.Automatic).Select(dependency => (dependency.Dependent, dependency.DependsOn)));
                var broken = operations.Where(operation => operation.BreaksDependents).Select(operation => operation.Element).Where(id => Target.Find(id) is not null).SelectMany(WithCopies)
                    .Concat(dropped).Distinct()

                    // What is around says more than its parts.
                    .OrderBy(id => id.Name.Parts.Length).ThenBy(id => id);
                foreach (var needed in broken)
                {
                    foreach (var dependent in Target.Dependencies.DependentsOf(needed)
                        .Where(dependency => dependency.Kind != DependencyKind.Soft).Select(dependency => dependency.Dependent).Distinct())
                    {
                        if (dropped.Contains(dependent) || (carried.Contains((dependent, needed)) && !dropped.Contains(needed)) || Target.Find(dependent) is not { } current || IsPartOf(dependent, needed) || IsCopy(current, needed) || reported.Contains(dependent))
                        {
                            continue;
                        }

                        var id = dependent;
                        var wanted = Source.Find(id);
                        if (wanted is not null && changed.Contains(id) && !Needs(id, needed))
                        {
                            // Its own change is enough, if it comes first.
                            continue;
                        }

                        if (wanted is not null && IsChangedWithOrigin(current, wanted, needed))
                        {
                            continue;
                        }

                        if (wanted is { Provider: null } && _filter.Includes(Source.TopLevelOf(id)) && IsReplacedBeside(needed) is var isBeside && ReattachedOf(current, needed, isBeside) is { IsEmpty: false } properties)
                        {
                            // It goes from the old one to the new one, with its data.
                            if (reattached.Add((dependent, needed)))
                            {
                                SetAgain(current, wanted, properties, isBeside ? null : needed);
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

                        hasChanged |= CreateAgain(current, needed);
                    }

                    if (hasChanged)
                    {
                        // What is dropped is not the same any more.
                        break;
                    }
                }
            }
            while (hasChanged);

            bool CreateAgain(Element current, ElementId needed)
            {
                var wanted = Source.Find(current.Id);
                if (wanted is null || wanted.Provider is not null || !_filter.Includes(Source.TopLevelOf(current.Id)) || !recreated.Add(current.Id))
                {
                    reported.Add(current.Id);
                    _diagnostics.Add(new(DeploymentPlan.StillNeeded, null, DeploymentMessages.PGDT4003(DisplayName(needed), needed, DisplayName(current.Id), current.Id)));
                    return false;
                }

                Recreate(current, wanted, DeploymentMessages.ReasonDependent(DisplayName(needed), needed));
                return true;
            }
        }

        /// <summary>Whether another element, such as the column of a partitioned table, needs the same and takes this one with it.</summary>
        private bool IsChangedWithOrigin(Element current, Element wanted, ElementId needed) => current.ImpliedBy is { } origin
            && _kinds.Get(current.Id.Kind).IsDecidedElsewhere(wanted, _context.Comparison) && Target.Dependencies.DependenciesOf(origin).Any(dependency => dependency.DependsOn.Equals(needed));

        /// <summary>Whether something comes from the element that contains the needed one, as for a column of a partition: the plan of that one takes care of it.</summary>
        private bool IsCopy(Element current, ElementId needed) => needed.Equals(current.ImpliedBy) && Target.ParentOf(current.Id) is not null;

        /// <summary>A column, with those that its change also changes.</summary>
        private IEnumerable<ElementId> WithCopies(ElementId id) => Target.Dependencies.DependentsOf(id).Select(dependency => dependency.Dependent).Distinct()
            .Where(dependent => IsCopy(Target.Find(dependent)!, id)).SelectMany(WithCopies).Prepend(id);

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
            [.. operations.Where(operation => operation.Kind == OperationKind.Drop).Select(operation => operation.Element).Where(id => Target.Find(id) is not null)
                .SelectMany(id => Target.Find(id)!.SelfAndDescendants()).Select(element => element.Id)];

        /// <summary>Adds what PostgreSQL drops with something else, and says what was added.</summary>
        private HashSet<ElementId> AddCarried(HashSet<ElementId> dropped)
        {
            var carried = new HashSet<ElementId>();
            while (Target.Dependencies.Dependencies.Where(dependency => dependency.Kind == DependencyKind.Automatic && dropped.Contains(dependency.DependsOn)
                && !carried.Contains(dependency.Dependent) && Source.Find(dependency.Dependent) is null).Select(dependency => dependency.Dependent).ToList() is { Count: > 0 } found)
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
        private void SetAgain(Element current, Element wanted, ImmutableArray<ElementProperty> properties, ElementId? left = null) => Change(wanted.Id, known => known with
        {
            Properties =
            [
                .. known.Properties.Where(property => !properties.Contains(property.Property)),
                .. properties.Select(property => known.Find(property) ?? new PropertyDifference(property, wanted.ValueOf(property), current.ValueOf(property)))
                    .Select(difference => left is null ? difference : difference with { Leaves = difference.Leaves.Add(left) }),
            ],
        });

        /// <summary>Whether the old version of an element is still there when the new one is made.</summary>
        private bool IsReplacedBeside(ElementId target)
        {
            var id = Target.TopLevelOf(target);
            var kinds = _operations.GetValueOrDefault(id, []).Where(operation => operation.Element.Equals(id)).Select(operation => operation.Kind).ToList();
            return kinds.IndexOf(OperationKind.Create) is >= 0 and var created && kinds.LastIndexOf(OperationKind.Drop) > created;
        }

        private ImmutableArray<ElementProperty> ReattachedOf(Element current, ElementId needed, bool isBeside) =>
            _kinds.PartsOf(current.Id.Kind)[0] is IElementPlanner planner ? planner.GetReattached(current, Target.Find(Target.TopLevelOf(needed))!, isBeside, _context) : [];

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
        private bool Needs(ElementId dependent, ElementId needed)
        {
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
                known ??= new(DifferenceKind.Alter, Source.Find(id), Target.Find(id), [], []);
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
            var gone = DroppedBy(operations);
            AddCarried(gone);
            var kept = Target.Elements.SelectMany(element => element.SelfAndDescendants())

                .Where(element => !gone.Contains(element.Id)).SelectMany(element => OwnNamesOf(_kinds, element)).ToLookup(item => item.Name, item => item.Id);
            foreach (var operation in operations.Where(operation => operation.Kind == OperationKind.Create))
            {
                foreach (var (name, id) in Source.Find(operation.Element) is { } created ? NamesOf(_kinds, created) : [])
                {
                    if (kept[name].FirstOrDefault(other => !other.Equals(id)) is { } other)
                    {
                        _diagnostics.Add(new(DeploymentPlan.NameTaken, null, DeploymentMessages.PGDT4005(id, DisplayName(id), DisplayName(other))));
                    }
                }
            }

            // What is renamed cannot wait until something else goes.
            foreach (var step in _context.Renames.Steps.Where(step => _kinds.Contains(step.To.Kind)))
            {
                var names = OwnNamesOf(_kinds, _context.Target.Find(step.To) ?? step.Element).Select(item => item.Name).ToHashSet();
                if (_context.Target.Find(step.To) is not null && Target.Elements.SelectMany(element => element.SelfAndDescendants()).SelectMany(element => OwnNamesOf(_kinds, element))
                    .FirstOrDefault(item => names.Contains(item.Name) && !item.Id.Equals(step.To)) is { Id: { } other })
                {
                    _diagnostics.Add(new(DeploymentPlan.NameTaken, null, DeploymentMessages.PGDT4005(step.To, DisplayName(step.To), DisplayName(other))));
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
