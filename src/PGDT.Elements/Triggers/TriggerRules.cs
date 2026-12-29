using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Tables;
using PGDT.Elements.Views;
using PgSqlParser;

namespace PGDT.Elements.Triggers;

/// <summary>What PostgreSQL refuses together in a trigger, or on some tables.</summary>
internal static class TriggerRules
{
    /// <summary>PGDT1055: two clauses that a trigger cannot have together.</summary>
    public static readonly DiagnosticDescriptor Incompatible = new("PGDT1055", DiagnosticSeverity.Error);

    /// <summary>PGDT2068: a trigger that its table or its view cannot have.</summary>
    public static readonly DiagnosticDescriptor NotForTable = new("PGDT2068", DiagnosticSeverity.Error);

    /// <summary>PGDT2069: a trigger that a partition already gets from its table.</summary>
    public static readonly DiagnosticDescriptor AlreadyCopied = new("PGDT2069", DiagnosticSeverity.Error);

    private const string Referencing = "REFERENCING", ForEachRow = "FOR EACH ROW";

    /// <summary>Checks one statement.</summary>
    public static void CheckClauses(ElementBuilder trigger, CreateTrigStmt create, BindingContext context)
    {
        var (timing, events) = (trigger.Get(TriggerKind.Timing), trigger.Get(TriggerKind.Events));
        var isRow = trigger.Get(TriggerKind.IsForEachRow);
        if (timing == TriggerKind.InsteadOf)
        {
            Refuse(!isRow, "FOR EACH STATEMENT", "INSTEAD OF");
            Refuse(create.WhenClause is not null, "WHEN", "INSTEAD OF");
            Refuse(create.Columns.Count > 0, "UPDATE OF", "INSTEAD OF");
        }

        Refuse(isRow && events.Contains(TriggerKind.Truncate), ForEachRow, "TRUNCATE");
        ImmutableArray<TriggerTransition> transitions = [.. create.TransitionRels.Select(node => node.TriggerTransition)];
        foreach (var isNew in transitions.Where(item => !item.IsTable).Select(item => item.IsNew).Distinct())
        {
            Refuse(true, Referencing, isNew ? "NEW ROW" : "OLD ROW");
        }

        foreach (var group in transitions.Where(item => item.IsTable).GroupBy(item => item.IsNew).Where(group => group.Skip(1).Any()))
        {
            context.Diagnostics.Add(new(StatementOptions.RepeatedOption, trigger.Origin, ElementMessages.PGDT1019(group.Key ? "NEW TABLE" : "OLD TABLE")));
        }

        foreach (var column in create.Columns.Select(node => node.String.Sval).CountBy(name => name).Where(item => item.Value > 1))
        {
            context.Diagnostics.Add(new(StatementOptions.RepeatedOption, trigger.Origin, ElementMessages.PGDT1019(column.Key)));
        }

        if (transitions.IsEmpty)
        {
            return;
        }

        var (old, @new) = (trigger.Get(TriggerKind.OldTable), trigger.Get(TriggerKind.NewTable));
        if (timing != TriggerKind.After)
        {
            Refuse(true, Referencing, ToSql(timing!));
        }
        else if (events.Contains(TriggerKind.Truncate))
        {
            Refuse(true, Referencing, "TRUNCATE");
        }
        else if (events.Length > 1)
        {
            Refuse(true, Referencing, string.Join(" OR ", events.Select(ToSql)));
        }
        else
        {
            Refuse(create.Columns.Count > 0, Referencing, "UPDATE OF");
            Refuse(old is not null && events.Contains(TriggerKind.Insert), "OLD TABLE", "INSERT");
            Refuse(@new is not null && events.Contains(TriggerKind.Delete), "NEW TABLE", "DELETE");
            Refuse(old is not null && old == @new, $"OLD TABLE AS {old}", $"NEW TABLE AS {@new}");
        }

        void Refuse(bool isWrong, string clause, string other)
        {
            if (isWrong)
            {
                context.Diagnostics.Add(new(Incompatible, trigger.Origin, TriggerMessages.PGDT1055(trigger.Id.Name.Name, clause, other)));
            }
        }
    }

    /// <summary>Checks a trigger with its table, once all of them are known.</summary>
    public static void CheckTable(Element trigger, ValidationContext context)
    {
        if (context.Model.ParentOf(trigger.Id) is not { } table)
        {
            return;
        }

        var timing = trigger.Get(TriggerKind.Timing)!;
        var isRow = trigger.Get(TriggerKind.IsForEachRow);
        var hasRows = trigger.Get(TriggerKind.OldTable) is not null || trigger.Get(TriggerKind.NewTable) is not null;
        if (table.Id.Kind == ViewKind.KindId)
        {
            Refuse(isRow && timing != TriggerKind.InsteadOf, $"{ToSql(timing)} ... {ForEachRow}", "CREATE VIEW");
            Refuse(trigger.Get(TriggerKind.Events).Contains(TriggerKind.Truncate), "TRUNCATE", "CREATE VIEW");
            Refuse(hasRows, Referencing, "CREATE VIEW");
            return;
        }

        Refuse(timing == TriggerKind.InsteadOf, "INSTEAD OF", "CREATE TABLE");
        Refuse(isRow && hasRows && table.Get(TableKind.PartitionStrategy) is not null, $"{Referencing} ... {ForEachRow}", "PARTITION BY");
        Refuse(isRow && hasRows && table.Get(TableKind.PartitionOf) is not null, $"{Referencing} ... {ForEachRow}", "PARTITION OF");
        Refuse(isRow && hasRows && !table.Get(TableKind.Parents).IsEmpty, $"{Referencing} ... {ForEachRow}", "INHERITS");
        if (CopiedTo(table, context.Model.Find).FirstOrDefault(other => other.Id.Name.Name == trigger.Id.Name.Name) is { } origin)
        {
            context.Diagnostics.Add(new(AlreadyCopied, trigger.Origin, TriggerMessages.PGDT2069(table.Id, trigger.Id.Name.Name, origin.Id.Name.Qualifier!)));
        }

        void Refuse(bool isWrong, string clause, string definition)
        {
            if (isWrong)
            {
                context.Diagnostics.Add(new(NotForTable, trigger.Origin, TriggerMessages.PGDT2068(trigger.Id, clause, table.Id, definition)));
            }
        }
    }

    /// <summary>The triggers that a partition gets from the tables above it: those for each row.</summary>
    public static IEnumerable<Element> CopiedTo(Element table, Func<ElementId, Element?> find) => table.Get(TableKind.PartitionOf) is null ? []
        : TableInheritance.AncestorsOf(table, find).SelectMany(ancestor => ancestor.Children).Where(child => child.Id.Kind == TriggerKind.KindId && child.Get(TriggerKind.IsForEachRow));

    /// <summary>The key words of a timing or of an event.</summary>
    public static string ToSql(string word) => word.ToUpperInvariant();
}
