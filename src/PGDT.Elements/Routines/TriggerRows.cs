using System.Globalization;
using System.Runtime.CompilerServices;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Queries;
using PGDT.Elements.Tables;
using PGDT.Elements.Triggers;
using PGDT.Elements.Views;
using PGDT.Text;

namespace PGDT.Elements.Routines;

/// <summary>The columns of <c>NEW</c> and <c>OLD</c> in the functions of triggers: those of the tables that have the triggers.</summary>
internal static class TriggerRows
{
    private static readonly ConditionalWeakTable<Model, ILookup<string?, Element>> Tables = [];

    /// <summary>Reports the columns that no table with a trigger for this function has.</summary>
    public static void Validate(Element routine, ValidationContext context)
    {
        if (routine.Get(RoutineDefinition.RowColumns) is not { IsEmpty: false } columns
            || Tables.GetValue(context.Model, FindTables)[routine.Id.Name.ToString()].ToList() is not { Count: > 0 } tables || tables.Exists(table => table.Get(ViewDefinition.HasUnknownColumns)))
        {
            return;
        }

        // A function can choose with TG_TABLE_NAME: one table that has the column is enough.
        var known = tables.SelectMany(table => table.Children).Where(child => child.Id.Kind == ColumnKind.KindId).Select(column => column.Id.Name.Name).ToHashSet(StringComparer.Ordinal);
        var position = BodyPosition.Parse(routine.Get(RoutineDefinition.BodyPosition));
        var text = SourceText.From(routine.Get(RoutineDefinition.Body)!);
        foreach (var column in columns)
        {
            if (column.Split(':', 3) is [var start, var length, var written] && QualifiedName.Parse(written) is var name && !known.Contains(name.Name) && !QueryAnalysis.IsSystemColumn(name.Name))
            {
                var span = new TextSpan(int.Parse(start, CultureInfo.InvariantCulture), int.Parse(length, CultureInfo.InvariantCulture));
                var location = position is not null && routine.Origin is { } origin ? position.Locate(text, span, origin) : routine.Origin;
                context.Diagnostics.Add(new(QueryProblems.UnknownColumn, location, QueryMessages.PGDT2036(name.ToString())) { Severity = DiagnosticSeverity.Warning });
            }
        }
    }

    private static ILookup<string?, Element> FindTables(Model model) =>
        model.Elements.SelectMany(table => table.Children.Where(child => child.Id.Kind == TriggerKind.KindId).Select(trigger => (Function: trigger.Get(TriggerKind.Function), Table: table)))
            .ToLookup(item => item.Function, item => item.Table, StringComparer.Ordinal);
}
