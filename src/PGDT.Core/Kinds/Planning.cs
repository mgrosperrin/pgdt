using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Core.Refactoring;

namespace PGDT.Core.Kinds;

/// <summary>What an operation does.</summary>
public enum OperationKind
{
    /// <summary>Creates an element.</summary>
    Create,

    /// <summary>Changes an element in place.</summary>
    Alter,

    /// <summary>Changes an element with <c>CREATE OR REPLACE</c>.</summary>
    Replace,

    /// <summary>Renames an element or moves it to another schema.</summary>
    Rename,

    /// <summary>Drops an element.</summary>
    Drop,
}

/// <summary>When an operation runs. The order inside a phase comes from the dependencies.</summary>
public enum OperationPhase
{
    /// <summary>
    /// Before everything else, in a transaction of its own: the others can only use the result once it is committed, as
    /// for a new value of an enumeration. It must do no harm when the deployment then fails.
    /// </summary>
    First,

    /// <summary>
    /// New names, in the order of the Refactorlog. Before, everything has the names of the database; after, those of the
    /// Source. Only <see cref="IElementRenamer"/> and <see cref="IPartRenamer"/> give such operations.
    /// </summary>
    Rename,

    /// <summary>Before any structural change, such as dropping a foreign key.</summary>
    Early,

    /// <summary>With the other changes.</summary>
    Main,

    /// <summary>After the structural changes, such as creating a foreign key.</summary>
    Late,

    /// <summary>
    /// The end of the changes that are together, once several elements made room for each other, such as attaching a
    /// partition with other bounds.
    /// </summary>
    Final,

    /// <summary>Once every row is where it belongs: the foreign keys, for which PostgreSQL looks at the rows of both tables.</summary>
    References,

    /// <summary>
    /// After everything else is committed, such as building an index while the table is in use. When it fails, the database
    /// has all the rest, and nothing is missing that was dropped for a while.
    /// </summary>
    Last,
}

/// <summary>One step of a Deployment plan.</summary>
/// <param name="Element">The element it changes.</param>
/// <param name="Kind">What it does.</param>
/// <param name="Sql">One statement, without its final semicolon.</param>
/// <param name="Description">What it does, for people.</param>
public sealed record Operation(ElementId Element, OperationKind Kind, string Sql, Message Description)
{
    /// <summary>When it runs.</summary>
    public OperationPhase Phase { get; init; } = OperationPhase.Main;

    /// <summary>Why the deployment must not run it as it is, or <see langword="null"/>. An option can allow it.</summary>
    public Diagnostic? Refusal { get; init; }

    /// <summary>What stored data it can destroy, or <see langword="null"/>. Blocked by default.</summary>
    public Message? DataLoss { get; init; }

    /// <summary>
    /// The SQL condition that tells whether there is data to destroy, such as <c>EXISTS (SELECT FROM "app"."t")</c>. It
    /// runs before any other change, once everything has its new name (<see cref="OperationPhase.Rename"/>). Without it,
    /// the data is supposed to be there.
    /// </summary>
    public string? DataLossCondition { get; init; }

    /// <summary>
    /// The tables that <see cref="DataLossCondition"/> reads, by the names that they then have. The deployment locks them
    /// before it looks, so that nobody adds data before the change.
    /// </summary>
    public ImmutableArray<QualifiedName> DataLossTables { get; init; } = [];

    /// <summary>The roles that must exist, by name. PGDT never creates one (ADR 0004).</summary>
    public ImmutableArray<string> Roles { get; init; } = [];

    /// <summary>
    /// Whether PostgreSQL refuses it while something depends on the element, or on the part of it that
    /// <see cref="Element"/> is. The dependents are then dropped before and created again after. Always so for a Drop.
    /// </summary>
    public bool BreaksDependents { get; init; } = Kind == OperationKind.Drop;

    /// <summary>
    /// Other elements of the Target that PostgreSQL does not accept while it runs, such as the foreign keys to a table that
    /// loses a partition for a while. They are dropped before and created again after, like the dependents.
    /// </summary>
    public ImmutableArray<ElementId> BreaksElements { get; init; } = [];

    /// <summary>The elements whose changes in the same phase come before it, when the dependencies do not say so.</summary>
    public ImmutableArray<ElementId> RunsAfter { get; init; } = [];

    /// <summary>Why it is needed when the Difference does not show it, such as a view that must be created again.</summary>
    public Message? Reason { get; init; }

    /// <summary>Whether PostgreSQL refuses it in a transaction, such as <c>CREATE INDEX CONCURRENTLY</c>.</summary>
    public bool NonTransactional { get; init; }

    /// <summary>
    /// Whether the element uses the new version of what is replaced from then on, and nothing of the old one. The operations
    /// after this one then wait until the new version is complete.
    /// </summary>
    public bool Reattaches { get; init; }

    /// <summary>
    /// What the element does not use any more from then on, so that it can be dropped, even when the operations after this
    /// one use its new version: see <see cref="PropertyDifference.Leaves"/>.
    /// </summary>
    public ImmutableArray<ElementId> Leaves { get; init; } = [];

    /// <summary>
    /// Whether it must be in the same transaction as the operation after it, even when each has its own: what is between
    /// the two would confuse the next deployment. Set by the planner.
    /// </summary>
    public bool JoinsNext { get; init; }

    /// <summary>
    /// The table that shows its rows to more or fewer roles with it. All such operations of one table are in one transaction,
    /// even when each has its own: a deployment that stops in the middle must not show rows that both versions hide.
    /// </summary>
    public ElementId? Protects { get; init; }

    /// <summary>
    /// Whether it concerns every project of the database, whatever the schema: PostgreSQL has an extension only once, and
    /// moving it breaks what calls it by its old name. It does not run when the Target has objects that the Source does
    /// not know, because they can belong to another project (ADR 0011).
    /// </summary>
    public bool ConcernsWholeDatabase { get; init; }

    /// <summary>
    /// What PostgreSQL must have as settings while it runs, such as the <c>search_path</c> of the names in the text of a
    /// function. The session has its own values again after. The values are SQL.
    /// </summary>
    public ImmutableArray<(string Name, string Value)> Settings { get; init; } = [];

    /// <summary>
    /// The settings in place of <see cref="Settings"/> when it comes before something that the element only prefers to have
    /// (<see cref="DependencyKind.Soft"/>), as when two functions call each other. Without any, the order does not matter.
    /// </summary>
    public ImmutableArray<(string Name, string Value)> SettingsWhenEarly { get; init; } = [];

    /// <summary>Whether it stops all use of a table while it runs, for a time that grows with the data.</summary>
    public bool RequiresExclusiveLock { get; init; }
}

/// <summary>Turns Differences into SQL.</summary>
public interface IElementPlanner : IElementPart
{
    /// <summary>
    /// The operations for one Difference, in order. <see cref="PlanningContext"/> calls it when the element is created
    /// or dropped, or when a property of this part differs; the children are planned separately.
    /// </summary>
    /// <remarks>
    /// A kind that cannot change an element in place gives a <see cref="OperationKind.Drop"/> and a
    /// <see cref="OperationKind.Create"/>: the planner then takes care of what depends on it. A facet gets a Create
    /// for an element that its kind creates, for the first time or again, and nothing for a Drop.
    /// <para>
    /// The Source is what the element must be in the end: an unmanaged property that the project does not specify has
    /// its current value there, so that creating the element again does not lose it.
    /// </para>
    /// </remarks>
    IEnumerable<Operation> Plan(Difference difference, PlanningContext context);

    /// <summary>
    /// Whether to set a property that nobody can compare: when the two values are the same after all, the operation of
    /// <see cref="Plan"/> changes nothing and costs nothing, as for a default value. Otherwise the property stays as it is.
    /// </summary>
    bool CanSetAgain(ElementProperty definition) => false;

    /// <summary>
    /// For a kind of children: whether the statement that creates the parent also creates this one, as a column. If
    /// not, <see cref="Plan"/> is called for it after its parent.
    /// </summary>
    bool IsCreatedWithParent(Element child) => false;

    /// <summary>
    /// For a kind of children: whether <c>CREATE</c> can also say it in the script of a project, where no order counts
    /// (<see cref="PlanningContext.IsDefinition"/>). A foreign key can only wait for its table in a deployment.
    /// </summary>
    bool IsDefinedWithParent(Element child) => IsCreatedWithParent(child);

    /// <summary>
    /// What the statement of the parent could not say about a child that it created, such as a comment. The facets of
    /// the child and its own children are planned separately.
    /// </summary>
    IEnumerable<Operation> PlanCreatedWithParent(Element child, PlanningContext context) => [];

    /// <summary>
    /// For a kind of children: whether dropping the parent is enough. If not, as for a foreign key that would make it
    /// fail, <see cref="Plan"/> is called for it before its parent.
    /// </summary>
    bool IsDroppedWithParent(Element child) => true;

    /// <summary>For a facet: whether it is asked about each element that is created, even without any of its properties.</summary>
    bool CompletesEveryElement => false;

    /// <summary>
    /// Whether PostgreSQL cannot make a change in place, so that a new element must replace the old one. Called for the
    /// kind of an element that both sides have; the difference includes its children.
    /// </summary>
    bool MustReplace(Difference difference, PlanningContext context) => false;

    /// <summary>
    /// For a kind whose new element can exist beside the old one: gives the old one another name for a while. What uses
    /// it goes from one to the other before the old one is dropped, and so keeps its data.
    /// </summary>
    /// <param name="difference">The change that needs a new element.</param>
    /// <param name="context">The deployment.</param>
    /// <returns><see langword="null"/> to drop the old one first.</returns>
    ReplacedElement? SetAside(Difference difference, PlanningContext context) => null;

    /// <summary>
    /// The properties to set again so that an element that stays leaves the old version of another one: the type of a
    /// column, or its default value. Empty when only a new element can do it.
    /// </summary>
    /// <param name="current">The element in the Target.</param>
    /// <param name="replaced">What it uses, in the Target.</param>
    /// <param name="isBeside">
    /// Whether the new version exists beside the old one (<see cref="SetAside"/>). If not, the old one goes first, and the
    /// element must do without it for a while: the operations follow <see cref="PropertyDifference.Leaves"/>.
    /// </param>
    /// <param name="context">The deployment.</param>
    ImmutableArray<ElementProperty> GetReattached(Element current, Element replaced, bool isBeside, PlanningContext context) => [];
}

/// <summary>An element that gave its name to the one that replaces it.</summary>
/// <param name="Element">The element, with the name that it has for a while.</param>
/// <param name="Operations">What gives it this name.</param>
public sealed record ReplacedElement(Element Element, ImmutableArray<Operation> Operations)
{
    /// <summary>The new element as it is first created, when what goes to it needs it to look like the old one.</summary>
    public Element? Transitional { get; init; }

    /// <summary>What makes it the wanted one, once nothing uses the old one.</summary>
    public ImmutableArray<Operation> Completion { get; init; } = [];
}

/// <summary>What a planner can see. Immutable.</summary>
public sealed class PlanningContext(ElementKindRegistry kinds, ComparisonContext comparison, int postgresVersion, KindServices? services = null)
    : KindContext(services)
{
    /// <summary>What the comparison saw, for what a kind asks in both phases.</summary>
    public ComparisonContext Comparison => comparison;

    /// <summary>The wanted structure.</summary>
    public Model Source => comparison.Source;

    /// <summary>The current structure.</summary>
    public Model Target => comparison.Target;

    /// <summary>The PostgreSQL major version of the Target.</summary>
    public int PostgresVersion { get; } = postgresVersion;

    /// <summary>
    /// Whether the statements are for the scripts of a project, and not for a database: <c>CREATE</c> says all that it can
    /// (ADR 0009), and the tables can reference each other.
    /// </summary>
    public bool IsDefinition { get; init; }

    /// <summary>The options of the deployment.</summary>
    public OptionSet Options => comparison.Options;

    /// <summary>
    /// What an element is called until the renames, in <see cref="OperationPhase.First"/> and in the scripts of the user
    /// that run before.
    /// </summary>
    public ElementId ToDatabase(ElementId id) => comparison.Renames.ToDatabase(id);

    /// <summary>What the deployment renames before anything else.</summary>
    public TargetRenames Renames => comparison.Renames;

    /// <summary>Whether both sides have an element, with the same content.</summary>
    public bool IsUnchanged(ElementId id) =>
        Source.Find(id) is { } wanted && Target.Find(id) is { } current && new ElementComparer(kinds, comparison).Compare(wanted, current) is null;

    /// <summary>The operations for a Difference, from its kind, the facets of the kind, and its children.</summary>
    /// <exception cref="InvalidOperationException">Something differs that nothing can plan.</exception>
    public ImmutableArray<Operation> Plan(Difference difference)
    {
        ArgumentNullException.ThrowIfNull(difference);
        if (difference is { Source: { } wanted, Target: { } current })
        {
            var complete = wanted.ToBuilder();
            KeepUnmanaged(complete, current);
            difference = difference with { Source = complete.Build() };
        }

        var planner = kinds.PartsOf(difference.Id.Kind)[0] as IElementPlanner;
        var mustReplace = difference is { Source: not null, Target: not null } && (difference.Recreation is not null || planner?.MustReplace(difference, this) == true);
        if (mustReplace && planner?.SetAside(difference, this) is { } old)
        {
            var operations = old.Operations
                .Concat(Plan(new(DifferenceKind.Create, old.Transitional ?? difference.Source, null, [], [])))
                .Concat(Plan(new(DifferenceKind.Drop, null, old.Element, [], []) { Id = difference.Id }))
                .Concat(old.Completion);
            return [.. operations.Select(operation => operation with { Reason = operation.Reason ?? difference.Recreation })];
        }

        if (mustReplace && difference is { Source: { } created, Target: { } replaced })
        {
            return
            [
                .. Plan(new(DifferenceKind.Drop, null, replaced, [], []))
                    .Concat(Plan(new(DifferenceKind.Create, created, null, [], [])))
                    .Select(operation => operation with { Reason = operation.Reason ?? difference.Recreation }),
            ];
        }

        var id = difference.Id;
        var parts = kinds.PartsOf(id.Kind);
        ImmutableArray<Operation> own = IsFor(parts[0], isKind: true) ? [.. PlannerOf(parts[0]).Plan(difference, this)] : [];
        var isDropped = difference.Kind == DifferenceKind.Drop;
        var isCreated = difference.Kind == DifferenceKind.Create
            || (difference.Kind == DifferenceKind.Alter && own.Any(operation => operation.Kind == OperationKind.Create && operation.Element.Equals(id)));
        var dropped = isDropped || (isCreated && difference.Target is not null) ? difference.Target!.Children : [];
        return
        [
            .. dropped
                .Where(child => !PlannerOf(kinds.Get(child.Id.Kind)).IsDroppedWithParent(child))
                .SelectMany(child => Plan(new(DifferenceKind.Drop, null, child, [], []))),
            .. own,
            .. isCreated ? PlanAdditions(difference.Source!) : [],
            .. isCreated || isDropped ? [] : parts.Skip(1).Where(facet => IsFor(facet, isKind: false)).SelectMany(facet => PlannerOf(facet).Plan(difference, this)),
            .. isCreated ? [] : difference.Children.SelectMany(child => Plan(child)),
        ];

        bool IsFor(IElementPart part, bool isKind) =>
            (isKind && (difference.Kind != DifferenceKind.Alter || difference.Find(ElementProperty.Comment) is not null))
            || part.Properties.Any(property => difference.Find(property) is not null);
    }

    /// <summary>What completes an element that now exists: its facets, then its children.</summary>
    private IEnumerable<Operation> PlanAdditions(Element element)
    {
        var creation = new Difference(DifferenceKind.Create, element, null, [], []);
        return kinds.PartsOf(element.Id.Kind).Skip(1)
            .Where(facet => facet.Properties.Any(property => element.ValueOf(property) is not null) || (facet as IElementPlanner)?.CompletesEveryElement == true)
            .SelectMany(facet => PlannerOf(facet).Plan(creation, this))
            .Concat(element.Children.SelectMany(child => PlannerOf(kinds.Get(child.Id.Kind)) is var planner && (IsDefinition ? planner.IsDefinedWithParent(child) : planner.IsCreatedWithParent(child))
                ? [.. planner.PlanCreatedWithParent(child, this), .. PlanAdditions(child)]
                : Plan(new(DifferenceKind.Create, child, null, [], []))));
    }

    /// <summary>Completes an element of the Source with what it leaves unmanaged, children included.</summary>
    private void KeepUnmanaged(ElementBuilder source, Element target)
    {
        foreach (var property in kinds.PartsOf(target.Id.Kind).SelectMany(part => part.Properties))
        {
            if (property.Absence != PropertyAbsence.Unmanaged || target.ValueOf(property) is not { } value)
            {
                continue;
            }

            if (!source.Values.TryGetValue(property.Name, out var wanted))
            {
                source.Values.Add(property.Name, value);
            }
            else if (wanted is PropertyValue.Map map && value is PropertyValue.Map current)
            {
                source.Values[property.Name] = new PropertyValue.Map(current.Entries.SetItems(map.Entries));
            }
        }

        var children = source.Children.ToDictionary(child => child.Id);
        foreach (var child in target.Children)
        {
            if (children.TryGetValue(child.Id, out var match))
            {
                KeepUnmanaged(match, child);
            }
        }
    }

    private static IElementPlanner PlannerOf(IElementPart part) => part as IElementPlanner
        ?? throw new InvalidOperationException($"{part.GetType().Name} cannot plan changes.");
}
