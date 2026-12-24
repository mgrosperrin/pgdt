using System.Collections.Immutable;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;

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
    /// <summary>Before any structural change, such as dropping a foreign key.</summary>
    Early,

    /// <summary>With the other changes.</summary>
    Main,

    /// <summary>After the structural changes, such as creating a foreign key.</summary>
    Late,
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

    /// <summary>What stored data it can destroy, or <see langword="null"/>. Blocked by default.</summary>
    public Message? DataLoss { get; init; }

    /// <summary>Why it is needed when the Difference does not show it, such as a view that must be created again.</summary>
    public Message? Reason { get; init; }

    /// <summary>Whether PostgreSQL refuses it in a transaction, such as <c>CREATE INDEX CONCURRENTLY</c>.</summary>
    public bool NonTransactional { get; init; }

    /// <summary>Whether it stops all use of a table while it runs, for a time that grows with the data.</summary>
    public bool RequiresExclusiveLock { get; init; }
}

/// <summary>Turns Differences into SQL.</summary>
public interface IElementPlanner : IElementPart
{
    /// <summary>
    /// The operations for one Difference, in order. <see cref="PlanningContext"/> calls it when the element is created,
    /// dropped or renamed, or when a property of this part differs; the children are planned separately.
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
    /// For a kind of children: whether the statement that creates the parent also creates this one, as a column. If
    /// not, <see cref="Plan"/> is called for it after its parent.
    /// </summary>
    bool IsCreatedWithParent(Element child) => false;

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
}

/// <summary>What a planner can see. Immutable.</summary>
public sealed class PlanningContext(ElementKindRegistry kinds, ComparisonContext comparison, int postgresVersion, KindServices? services = null)
    : KindContext(services)
{
    /// <summary>The wanted structure.</summary>
    public Model Source => comparison.Source;

    /// <summary>The current structure.</summary>
    public Model Target => comparison.Target;

    /// <summary>The PostgreSQL major version of the Target.</summary>
    public int PostgresVersion { get; } = postgresVersion;

    /// <summary>The options of the deployment.</summary>
    public OptionSet Options => comparison.Options;

    /// <summary>The id that an element of the Target has once everything is renamed.</summary>
    public ElementId ToSource(ElementId targetId) => comparison.ToSource(targetId);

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
            (isKind && (difference.Kind != DifferenceKind.Alter || difference.IsRenamed || difference.Find(ElementProperty.Comment) is not null))
            || part.Properties.Any(property => difference.Find(property) is not null);

    }

    /// <summary>What completes an element that now exists: its facets, then its children.</summary>
    private IEnumerable<Operation> PlanAdditions(Element element)
    {
        var creation = new Difference(DifferenceKind.Create, element, null, [], []);
        return kinds.PartsOf(element.Id.Kind).Skip(1)
            .Where(facet => facet.Properties.Any(property => element.ValueOf(property) is not null))
            .SelectMany(facet => PlannerOf(facet).Plan(creation, this))
            .Concat(element.Children.SelectMany(child => PlannerOf(kinds.Get(child.Id.Kind)) is var planner && planner.IsCreatedWithParent(child)
                ? [.. planner.PlanCreatedWithParent(child, this), .. PlanAdditions(child)]
                : Plan(new(DifferenceKind.Create, child, null, [], []))));
    }

    /// <summary>Completes an element of the Source with what it leaves unmanaged, children included.</summary>
    private void KeepUnmanaged(ElementBuilder source, Element target)
    {
        foreach (var property in kinds.PartsOf(target.Id.Kind).SelectMany(part => part.Properties))
        {
            if (property.Absence == PropertyAbsence.Unmanaged && !source.Values.ContainsKey(property.Name)
                && comparison.ToSource(target.ValueOf(property)) is { } value)
            {
                source.Values.Add(property.Name, value);
            }
        }

        var children = source.Children.ToDictionary(child => child.Id);
        foreach (var child in target.Children)
        {
            if (children.TryGetValue(comparison.ToSource(child.Id), out var match))
            {
                KeepUnmanaged(match, child);
            }
        }
    }

    private static IElementPlanner PlannerOf(IElementPart part) => part as IElementPlanner
        ?? throw new InvalidOperationException($"{part.GetType().Name} cannot plan changes.");
}

/// <summary>Offers files to start from, in <c>pgdt new</c> and in the IDEs.</summary>
public interface IItemTemplateSource : IElementKind
{
    /// <summary>The templates.</summary>
    ImmutableArray<ItemTemplate> Templates { get; }
}

/// <summary>A definition script to start from.</summary>
/// <param name="Name">The name on the command line, such as <c>table</c>. It is stable.</param>
/// <param name="DisplayName">The name for people.</param>
/// <param name="Content">
/// The script, with <c>$schema$</c> and <c>$name$</c> where the names go, already in quotes when they need them.
/// </param>
public sealed record ItemTemplate(string Name, Message DisplayName, string Content);
