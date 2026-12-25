using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Indexes;
using PGDT.Elements.Tables;

namespace PGDT.Elements.Constraints;

/// <summary>The statements that change a constraint.</summary>
internal sealed class ConstraintPlan(Difference difference, PlanningContext context)
{
    private readonly ElementId _id = difference.Id;
    private readonly string _table = $"ALTER TABLE {difference.Id.Name.Qualifier!.ToSql()}";
    private readonly string _name = SqlIdentifier.Quote(difference.Id.Name.Name);

    /// <summary>The operations, in order.</summary>
    public IEnumerable<Operation> Operations() => difference switch
    {
        { Kind: DifferenceKind.Create, Source: { } wanted } => Create(wanted),
        { Kind: DifferenceKind.Drop, Target: { } current } => [Drop(current)],
        { Source: { } wanted, Target: { } current } => CanAlter(wanted) ? Alter(wanted, current) : [Drop(current), .. Create(wanted)],
        _ => [],
    };

    /// <summary>The statement for the comment of a constraint.</summary>
    public static Operation Comment(Element constraint) => new(
        constraint.Id,
        OperationKind.Alter,
        $"COMMENT ON CONSTRAINT {SqlIdentifier.Quote(constraint.Id.Name.Name)} ON {constraint.Id.Name.Qualifier!.ToSql()} IS {SqlLiteral.Quote(constraint.Comment)}",
        ConstraintMessages.PlanCommentConstraint(constraint.Id))
    { Phase = PhaseOf(constraint) };

    /// <summary>Whether the constraint can stay. PostgreSQL can change little in place.</summary>
    private bool CanAlter(Element wanted) => difference.Properties.All(item =>
        ReferenceEquals(item.Property, ElementProperty.Comment)
        || ReferenceEquals(item.Property, ConstraintKind.IsNotValidated)
        || (!IndexPlan.IsPartitioned(_id, context) && (ReferenceEquals(item.Property, IndexDefinition.Storage) || ReferenceEquals(item.Property, IndexDefinition.Tablespace)))
        || ReferenceEquals(item.Property, IndexDefinition.IsReplicaIdentity)
        || (wanted.Get(ConstraintKind.Type) == ConstraintKind.ForeignKey
            && (ReferenceEquals(item.Property, ConstraintKind.IsDeferrable) || ReferenceEquals(item.Property, ConstraintKind.IsInitiallyDeferred))));

    private IEnumerable<Operation> Create(Element wanted)
    {
        foreach (var operation in NotNullNames.Release(_id, _id.Name.Name, context))
        {
            yield return operation;
        }

        yield return new(_id, OperationKind.Create, $"{_table} ADD {ConstraintKind.Definition(wanted)}", ConstraintMessages.PlanCreateConstraint(_id))
        {
            Phase = PhaseOf(wanted),
            RequiresExclusiveLock = !wanted.Get(ConstraintKind.IsNotEnforced),
        };
        foreach (var operation in IndexPlan.SetReplicaIdentity(wanted))
        {
            yield return operation;
        }

        if (wanted.Comment is not null)
        {
            yield return Comment(wanted);
        }
    }

    private Operation Drop(Element current)
    {
        var isEarly = current.Get(ConstraintKind.Type) == ConstraintKind.ForeignKey;
        return new(_id, OperationKind.Drop, $"{_table} DROP CONSTRAINT {SqlIdentifier.Quote(current.Id.Name.Name)}", ConstraintMessages.PlanDropConstraint(_id))
        {
            Phase = isEarly ? OperationPhase.Early : OperationPhase.Main,
        };
    }

    private IEnumerable<Operation> Alter(Element wanted, Element current)
    {
        foreach (var operation in IndexPlan.AlterOptions(difference, IndexKind.NameInSchema(_id)))
        {
            yield return operation;
        }

        foreach (var operation in difference.Find(IndexDefinition.IsReplicaIdentity) is null ? [] : IndexPlan.SetReplicaIdentity(wanted))
        {
            yield return operation;
        }

        if (difference.Find(ConstraintKind.IsDeferrable) is not null || difference.Find(ConstraintKind.IsInitiallyDeferred) is not null)
        {
            var timing = !wanted.Get(ConstraintKind.IsDeferrable) ? "NOT DEFERRABLE"
                : $"DEFERRABLE INITIALLY {(wanted.Get(ConstraintKind.IsInitiallyDeferred) ? "DEFERRED" : "IMMEDIATE")}";
            yield return Change($"ALTER CONSTRAINT {_name} {timing}", ConstraintMessages.PlanAlterConstraint(_id));
        }

        if (difference.Find(ConstraintKind.IsNotValidated) is not null)
        {
            // It reads the whole table, but does not stop those who use it.
            yield return Change($"VALIDATE CONSTRAINT {_name}", ConstraintMessages.PlanValidateConstraint(_id)) with { Phase = OperationPhase.Late };
        }

        if (difference.Find(ElementProperty.Comment) is not null)
        {
            yield return Comment(wanted);
        }
    }

    private Operation Change(string action, Message description) => new(_id, OperationKind.Alter, $"{_table} {action}", description);

    private static OperationPhase PhaseOf(Element constraint) =>
        constraint.Get(ConstraintKind.Type) == ConstraintKind.ForeignKey ? OperationPhase.Late : OperationPhase.Main;
}
