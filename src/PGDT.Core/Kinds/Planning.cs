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
public interface IElementPlanner : IElementKind
{
    /// <summary>
    /// The operations for one Difference, in order. An element that cannot be changed in place gives a
    /// <see cref="OperationKind.Drop"/> and a <see cref="OperationKind.Create"/>: the planner then takes care of what
    /// depends on it.
    /// </summary>
    IEnumerable<Operation> Plan(Difference difference, PlanningContext context);
}

/// <summary>What a planner can see. Immutable.</summary>
public sealed class PlanningContext(ElementKindRegistry kinds, Model source, Model target, int postgresVersion, OptionSet options)
{
    /// <summary>The wanted structure.</summary>
    public Model Source { get; } = source;

    /// <summary>The current structure.</summary>
    public Model Target { get; } = target;

    /// <summary>The PostgreSQL major version of the Target.</summary>
    public int PostgresVersion { get; } = postgresVersion;

    /// <summary>The options of the deployment.</summary>
    public OptionSet Options { get; } = options;

    /// <summary>
    /// The operations for a Difference, from the planner of its kind. A kind calls this for the children it does not
    /// write itself.
    /// </summary>
    public IEnumerable<Operation> Plan(Difference difference)
    {
        ArgumentNullException.ThrowIfNull(difference);
        return kinds.Get(difference.Id.Kind) is IElementPlanner planner
            ? planner.Plan(difference, this)
            : throw new InvalidOperationException($"The kind {difference.Id.Kind} has no planner.");
    }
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
