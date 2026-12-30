using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Elements.Expressions;
using PGDT.Elements.Queries;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
using PgSqlParser;

namespace PGDT.Elements.Triggers;

/// <summary>Finds the function and the columns that a trigger uses.</summary>
internal sealed class TriggerResolver(ElementBuilder trigger, ResolutionContext context)
{
    /// <summary>PGDT2067: a function that a trigger cannot call.</summary>
    public static readonly DiagnosticDescriptor NotTriggerFunction = new("PGDT2067", DiagnosticSeverity.Error);

    /// <summary>PGDT2070: a condition that uses a value that does not exist when the trigger runs.</summary>
    public static readonly DiagnosticDescriptor NoValue = new("PGDT2070", DiagnosticSeverity.Error);

    private static readonly QualifiedName TriggerType = new(CatalogPack.SystemSchema, "trigger");

    private readonly ProjectCatalog _catalog = new(trigger, context);
    private readonly Element _table = context.Parent!;

    private readonly ScriptPlaces _places = ScriptPlaces.Take(trigger);

    /// <summary>Does the work.</summary>
    public void Resolve()
    {
        if (trigger.Get(TriggerKind.IsStateAlone) && _table.Get(TableKind.PartitionStrategy) is not null)
        {
            Report(UnsupportedClause.Unsupported, ElementMessages.PGDT1021("ONLY"));
        }

        trigger.Set(TriggerKind.IsStateAlone, false);
        if (trigger.Get(TriggerKind.IsConstraint) && _table.Children.Any(child => child.Id.Equals(ConstraintKind.IdOf(_table.Id.Name, trigger.Id.Name.Name))))
        {
            Report(ConstraintBinder.RepeatedName, ConstraintMessages.PGDT1027(_table.Id, trigger.Id.Name.Name));
        }

        // The script can write the name of the table without its schema.
        trigger.Set(TriggerKind.Columns, ConstraintKind.ColumnsOf(_table.Id.Name, trigger.Get(TriggerKind.Columns).Select(column => column.Name.Name)));
        foreach (var column in trigger.Get(TriggerKind.Columns))
        {
            if (context.Symbols.Find(column) is null)
            {
                Report(ExpressionResolver.UnknownColumn, ExpressionMessages.PGDT2012(column.Name.Name, _table.Id));
            }
            else
            {
                context.AddDependency(trigger.Id, column, location: trigger.Origin);
            }
        }

        ResolveFunction();
        ResolveReference();
        ResolveCondition();
    }

    private void ResolveFunction()
    {
        var name = QualifiedName.Parse(trigger.Get(TriggerKind.Function)!);
        var answer = _catalog.ResolveRoutines(name, context.Options.SearchPath, 0);
        _catalog.Use(answer);

        // The arguments of the trigger are not those of the function, which has none, not even with a default value.
        if (answer.Items.FirstOrDefault(item => item.Arguments.IsEmpty) is not { } function)
        {
            if (answer.IsAbsent || answer.IsFound)
            {
                Report(ExpressionResolver.UnknownFunction, ExpressionMessages.PGDT2011(name, 0));
            }

            return;
        }

        trigger.Set(TriggerKind.Function, function.Name.ToString());
        if (_catalog.FindOwner(function) is { } owner)
        {
            context.AddDependency(trigger.Id, owner.Id, location: trigger.Origin);
        }

        if (!TriggerType.Equals(function.Returns))
        {
            Report(NotTriggerFunction, TriggerMessages.PGDT2067(trigger.Id, function.Name, function.Returns is { } type ? SqlTypeNames.ToDisplay(type) : "void"));
        }
    }

    private void ResolveReference()
    {
        if (trigger.Get(TriggerKind.WrittenReference) is not { } written)
        {
            return;
        }

        trigger.Set(TriggerKind.WrittenReference, null);
        var name = QualifiedName.Parse(written);
        if (context.Find(name, TableKind.RelationScope) is not [var other, ..])
        {
            Report(ExpressionResolver.UnknownRelation, ExpressionMessages.PGDT2014(name));
            return;
        }

        trigger.Set(TriggerKind.References, other);
        context.AddDependency(trigger.Id, other, isBreakable: true, location: trigger.Origin);
    }

    private void ResolveCondition()
    {
        var sql = trigger.Get(TriggerKind.Condition);
        if (TriggerCondition.Parse(sql) is not { } query)
        {
            return;
        }

        var locate = _places.Of(TriggerKind.Condition.Name, () => TriggerCondition.Parse(sql)?.WhereClause.Unwrap());
        if (query.Walk().Select(visit => visit.Node).OfType<SubLink>().FirstOrDefault() is { } inside)
        {
            context.Diagnostics.Add(new(ExpressionResolver.QueryInside, locate(inside.Location) ?? trigger.Origin, ExpressionMessages.PGDT2024(trigger.Id)));
            return;
        }

        var analysis = QueryAnalysis.Of(query, QuerySources.Of(context), TriggerCondition.RowsOf(trigger.Id));
        foreach (var (descriptor, message, location) in analysis.Problems.DistinctBy(problem => (problem.Descriptor, problem.Message)))
        {
            context.Diagnostics.Add(new(descriptor, locate(location) ?? trigger.Origin, message));
        }

        foreach (var call in query.Walk().Select(visit => visit.Node).OfType<FuncCall>())
        {
            if (analysis.Calls.FindRoutines(call) is { IsFound: true, IsComplete: true } found && found.Items.All(item => item.Kind is CatalogRoutineKind.Aggregate or CatalogRoutineKind.Window))
            {
                context.Diagnostics.Add(new(ExpressionResolver.AggregateInside, locate(call.Location) ?? trigger.Origin, ExpressionMessages.PGDT2031(found.Items[0].Name.Name)));
            }
        }

        foreach (var (node, use) in analysis.Uses)
        {
            Check(use, ((ColumnRef)node).Fields[^1].String?.Sval);
        }

        QueryResolver.AddDependencies(analysis, trigger.Id, trigger.Origin, context);
        new ExpressionResolver(trigger, table: null, context, query: analysis, body: new(context.Options.SearchPath, locate)).Resolve(query);
        trigger.Set(TriggerKind.Condition, TriggerCondition.ToSql(query));
    }

    /// <summary>A row only exists for some events, and PostgreSQL computes some columns after the triggers that come before the change.</summary>
    private void Check(ColumnUse use, string? column)
    {
        var row = (string)use.Item.Node;
        var isNew = row == QueryAnalysis.NewRow;
        var name = use.Index == ColumnUse.WholeRow ? row.ToUpperInvariant() : $"{row.ToUpperInvariant()}.{SqlIdentifier.Quote(column!)}";
        var missing = isNew ? TriggerKind.Delete : TriggerKind.Insert;
        if (!trigger.Get(TriggerKind.IsForEachRow))
        {
            Refuse("FOR EACH STATEMENT");
        }
        else if (trigger.Get(TriggerKind.Events).Contains(missing))
        {
            Refuse(TriggerRules.ToSql(missing));
        }
        else if (isNew && trigger.Get(TriggerKind.Timing) == TriggerKind.Before && (use.Index == ColumnUse.SystemColumn || _table.Children.Any(child => child.Get(ColumnKind.Generated) is not null
            && (use.Index == ColumnUse.WholeRow || child.Id.Name.Name == column))))
        {
            Refuse("BEFORE");
        }

        void Refuse(string clause) => Report(NoValue, TriggerMessages.PGDT2070(trigger.Id, name, clause));
    }

    private void Report(DiagnosticDescriptor descriptor, Message message) => context.Diagnostics.Add(new(descriptor, trigger.Origin, message));
}
