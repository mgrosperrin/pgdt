using PGDT.Core.Kinds;
using PGDT.Core.Modeling;

namespace PGDT.Elements.Triggers;

/// <summary>The statements that change a trigger.</summary>
internal static class TriggerPlan
{
    /// <summary>The operations, in order.</summary>
    /// <remarks>A view that the trigger names after <c>FROM</c> can need the table itself: the trigger then comes after both.</remarks>
    public static IEnumerable<Operation> Plan(Difference difference) => difference.Source?.Get(TriggerKind.References) is null ? InOrder(difference)
        : InOrder(difference).Select(operation => operation with { Phase = operation.Kind == OperationKind.Drop ? OperationPhase.Main : OperationPhase.Late });

    private static IEnumerable<Operation> InOrder(Difference difference)
    {
        var id = difference.Id;
        if (difference.Kind == DifferenceKind.Drop)
        {
            return [Drop(difference.Target!)];
        }

        var trigger = difference.Source!;
        if (difference.Kind == DifferenceKind.Create)
        {
            return [new(id, OperationKind.Create, Definition(trigger, orReplace: false), TriggerMessages.PlanCreateTrigger(id)), .. SetState(trigger, isNew: true), .. Comment(trigger, isNew: true)];
        }

        var hasOtherState = difference.Find(TriggerKind.State) is not null;
        var hasOtherComment = difference.Find(ElementProperty.Comment) is not null;
        if (difference.Properties.All(item => ReferenceEquals(item.Property, TriggerKind.State) || ReferenceEquals(item.Property, ElementProperty.Comment)))
        {
            return [.. hasOtherState ? SetState(trigger, isNew: false) : [], .. hasOtherComment ? Comment(trigger, isNew: false) : []];
        }

        // PostgreSQL does not replace constraint triggers. A trigger that is not for each row any more would leave its copies on
        // the partitions.
        if (trigger.Get(TriggerKind.IsConstraint) || difference.Target!.Get(TriggerKind.IsConstraint) || difference.Find(TriggerKind.IsForEachRow) is not null)
        {
            return [Drop(difference.Target!), new(id, OperationKind.Create, Definition(trigger, orReplace: false), TriggerMessages.PlanCreateTrigger(id)), .. SetState(trigger, isNew: true), .. Comment(trigger, isNew: true)];
        }

        // The new one is enabled, whatever the old one was. The comment stays.
        return
        [
            new(id, OperationKind.Replace, Definition(trigger, orReplace: true), TriggerMessages.PlanReplaceTrigger(id)),
            .. SetState(trigger, isNew: true), .. hasOtherComment ? Comment(trigger, isNew: false) : [],
        ];
    }

    /// <summary>The name that statements use: <c>"x" ON "app"."t"</c>.</summary>
    public static string NameToSql(ElementId trigger) => $"{SqlIdentifier.Quote(trigger.Name.Name)} ON {trigger.Name.Qualifier!.ToSql()}";

    private static Operation Drop(Element trigger) => new(trigger.Id, OperationKind.Drop, $"DROP TRIGGER {NameToSql(trigger.Id)}", TriggerMessages.PlanDropTrigger(trigger.Id));

    private static IEnumerable<Operation> SetState(Element trigger, bool isNew)
    {
        var state = trigger.Get(TriggerKind.State);
        if (!isNew || state is not null)
        {
            var action = state switch { TriggerKind.Disabled => "DISABLE", TriggerKind.Replica => "ENABLE REPLICA", TriggerKind.Always => "ENABLE ALWAYS", _ => "ENABLE" };
            yield return new(trigger.Id, OperationKind.Alter, $"ALTER TABLE {trigger.Id.Name.Qualifier!.ToSql()} {action} TRIGGER {SqlIdentifier.Quote(trigger.Id.Name.Name)}", TriggerMessages.PlanSetTriggerState(trigger.Id));
        }
    }

    private static IEnumerable<Operation> Comment(Element trigger, bool isNew)
    {
        if (!isNew || trigger.Comment is not null)
        {
            yield return new(trigger.Id, OperationKind.Alter, $"COMMENT ON TRIGGER {NameToSql(trigger.Id)} IS {SqlLiteral.Quote(trigger.Comment)}", TriggerMessages.PlanCommentTrigger(trigger.Id));
        }
    }

    private static string Definition(Element trigger, bool orReplace)
    {
        var columns = string.Join(", ", trigger.Get(TriggerKind.Columns).Select(column => SqlIdentifier.Quote(column.Name.Name)));
        var events = string.Join(" OR ", trigger.Get(TriggerKind.Events).Select(item => item == TriggerKind.Update && columns.Length > 0 ? $"UPDATE OF {columns}" : TriggerRules.ToSql(item)));
        string?[] lines =
        [
            $"CREATE {(orReplace ? "OR REPLACE " : "")}{(trigger.Get(TriggerKind.IsConstraint) ? "CONSTRAINT " : "")}TRIGGER {SqlIdentifier.Quote(trigger.Id.Name.Name)}",
            $"{TriggerRules.ToSql(trigger.Get(TriggerKind.Timing)!)} {events} ON {trigger.Id.Name.Qualifier!.ToSql()}",
            trigger.Get(TriggerKind.References) is { } other ? $"FROM {other.Name.ToSql()}" : null,
            trigger.Get(TriggerKind.IsDeferrable) ? $"DEFERRABLE{(trigger.Get(TriggerKind.IsInitiallyDeferred) ? " INITIALLY DEFERRED" : "")}" : null,
            Transitions() is { Length: > 0 } transitions ? $"REFERENCING {transitions}" : null,
            $"FOR EACH {(trigger.Get(TriggerKind.IsForEachRow) ? "ROW" : "STATEMENT")}",
            trigger.Get(TriggerKind.Condition) is { } condition ? $"WHEN ({condition})" : null,
            $"EXECUTE FUNCTION {QualifiedName.Parse(trigger.Get(TriggerKind.Function)!).ToSql()}({string.Join(", ", trigger.Get(TriggerKind.Arguments).Select(SqlLiteral.Quote))})",
        ];
        return string.Join('\n', lines.OfType<string>());

        string Transitions() => string.Join(' ', new[]
        {
            trigger.Get(TriggerKind.OldTable) is { } old ? $"OLD TABLE AS {SqlIdentifier.Quote(old)}" : null,
            trigger.Get(TriggerKind.NewTable) is { } added ? $"NEW TABLE AS {SqlIdentifier.Quote(added)}" : null,
        }.OfType<string>());
    }
}
