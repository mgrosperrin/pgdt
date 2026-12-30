using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Elements.Expressions;
using PGDT.Elements.Routines;
using PGDT.Elements.Tables;
using PGDT.Elements.Views;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Elements.Triggers;

/// <summary>A trigger of a table or of a view. Those that a partition gets from its table are not elements.</summary>
public sealed class TriggerKind : IElementKind, IStatementBinder, IReferenceResolver, IElementValidator, ICatalogReader, IPropertyComparer, IElementPlanner, IElementRenamer, INameRewriter
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "trigger";

    internal const string Before = "before", After = "after", InsteadOf = "instead of";

    internal const string Insert = "insert", Delete = "delete", Update = "update", Truncate = "truncate";

    internal const string Enabled = "enabled", Disabled = "disabled", Replica = "replica", Always = "always";

    /// <summary>When it runs: <c>before</c>, <c>after</c> or <c>instead of</c>.</summary>
    public static readonly ElementProperty<string?> Timing = ElementProperty.Text("timing", TriggerMessages.TriggerPropertyTiming());

    /// <summary>What makes it run: <c>insert</c>, <c>delete</c>, <c>update</c>, <c>truncate</c>, in this order.</summary>
    public static readonly ElementProperty<ImmutableArray<string>> Events = ElementProperty.TextList("events", TriggerMessages.TriggerPropertyEvents());

    /// <summary>The columns after <c>UPDATE OF</c>, in the order of their names: PostgreSQL gives no meaning to another one.</summary>
    public static readonly ElementProperty<ImmutableArray<ElementId>> Columns = ElementProperty.ReferenceList("columns", TriggerMessages.TriggerPropertyColumns());

    /// <summary>Whether it runs for each row, and not once for the statement.</summary>
    public static readonly ElementProperty<bool> IsForEachRow = ElementProperty.Flag("isForEachRow", TriggerMessages.TriggerPropertyForEachRow());

    /// <summary>The condition after <c>WHEN</c>.</summary>
    public static readonly ElementProperty<string?> Condition = ElementProperty.Sql("condition", TriggerMessages.TriggerPropertyCondition());

    /// <summary>The name of the table with the rows before the change.</summary>
    public static readonly ElementProperty<string?> OldTable = ElementProperty.Text("oldTable", TriggerMessages.TriggerPropertyOldTable());

    /// <summary>The name of the table with the rows after the change.</summary>
    public static readonly ElementProperty<string?> NewTable = ElementProperty.Text("newTable", TriggerMessages.TriggerPropertyNewTable());

    /// <summary>The complete name of the function that it calls. It can be the one of an extension.</summary>
    public static readonly ElementProperty<string?> Function = ElementProperty.Text("function", TriggerMessages.TriggerPropertyFunction());

    /// <summary>The arguments of the function. They are always texts.</summary>
    public static readonly ElementProperty<ImmutableArray<string>> Arguments = ElementProperty.TextList("arguments", TriggerMessages.TriggerPropertyArguments());

    /// <summary>Whether it is a <c>CONSTRAINT TRIGGER</c>.</summary>
    public static readonly ElementProperty<bool> IsConstraint = ElementProperty.Flag("isConstraint", TriggerMessages.TriggerPropertyConstraint());

    /// <summary>Whether a transaction can run it at its end.</summary>
    public static readonly ElementProperty<bool> IsDeferrable = ElementProperty.Flag("isDeferrable", TriggerMessages.TriggerPropertyDeferrable());

    /// <summary>Whether every transaction runs it at its end.</summary>
    public static readonly ElementProperty<bool> IsInitiallyDeferred = ElementProperty.Flag("isInitiallyDeferred", TriggerMessages.TriggerPropertyInitiallyDeferred());

    /// <summary>The other table that a constraint trigger names after <c>FROM</c>, as its function can read it.</summary>
    public static readonly ElementProperty<ElementId?> References = ElementProperty.Reference("references", TriggerMessages.TriggerPropertyReferences());

    /// <summary>When PostgreSQL uses it; <see langword="null"/> is <c>ENABLE TRIGGER</c>, as after <c>CREATE TRIGGER</c>.</summary>
    public static readonly ElementProperty<string?> State = ElementProperty.Text("state", TriggerMessages.TriggerPropertyState());

    /// <summary>The name after <c>FROM</c>, until it is resolved.</summary>
    internal static readonly ElementProperty<string?> WrittenReference = ElementProperty.Text("writtenReference", TriggerMessages.TriggerPropertyReferences(), PropertyComparison.NotCompared);

    /// <summary>Whether <c>ALTER TABLE ONLY</c> gives the state, until the table is known.</summary>
    internal static readonly ElementProperty<bool> IsStateAlone = ElementProperty.Flag("isStateAlone", TriggerMessages.TriggerPropertyState(), PropertyComparison.NotCompared);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => TriggerMessages.TriggerDisplayName();

    /// <inheritdoc />
    public ImmutableArray<string> ParentKinds => [TableKind.KindId, ViewKind.KindId];

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties =>
    [
        Timing, Events, Columns, IsForEachRow, Condition, OldTable, NewTable, Function, Arguments, IsConstraint, IsDeferrable, IsInitiallyDeferred, References, State,
        WrittenReference, IsStateAlone, ScriptPlaces.Property,
    ];

    /// <inheritdoc />
    public string DocumentationPage => "objects/triggers.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements =>
    [
        StatementShape.Of<CreateTrigStmt>(), StatementShape.Of<CommentStmt>(ObjectType.ObjectTrigger),
        .. TriggerBinder.States.Keys.Select(command => StatementShape.OfAlterTable(ObjectType.ObjectTable, command)),
    ];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } = [CatalogQuery.FromFile(typeof(TriggerKind), "triggers.sql", (row, context) =>
    {
        if (context.Find(new(row.GetFieldValue<uint>(2), row.GetFieldValue<uint>(3))) is not { } table)
        {
            return;
        }

        if (!row.IsDBNull(10))
        {
            context.Diagnostics.Add(new(TableKind.UnreadClauses, null, TableMessages.PGDT0018(table.Id, $"{row.GetString(10)} {SqlIdentifier.Quote(row.GetString(4))}")));
            return;
        }

        if (PostgresSqlParser.Instance.ParseScript(SourceText.From(row.GetString(5))).Statements is not [{ Statement: CreateTrigStmt definition }])
        {
            return;
        }

        var trigger = context.DefineChild(table, IdOf(table.Id.Name, row.GetString(4)), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)));
        TriggerBinder.Read(trigger, table.Id.Name, definition);
        trigger.Set(Function, new QualifiedName(row.GetString(6), row.GetString(7)).ToString())
            .Set(References, trigger.Get(WrittenReference) is { } other ? context.Find(new(row.GetFieldValue<uint>(2), row.GetFieldValue<uint>(11)))?.Id ?? TableKind.IdOf(QualifiedName.Parse(other)) : null)
            .Set(WrittenReference, null)
            .Set(State, row.GetString(8) switch { "D" => Disabled, "R" => Replica, "A" => Always, _ => null });
        trigger.Comment = row.IsDBNull(9) ? null : row.GetString(9);
    })];

    /// <summary>The id of a trigger.</summary>
    public static ElementId IdOf(QualifiedName table, string name)
    {
        ArgumentNullException.ThrowIfNull(table);
        return new(KindId, table.Append(name));
    }

    /// <summary>The names that PostgreSQL chooses for constraints avoid those of constraint triggers.</summary>
    public IEnumerable<TakenName> GetOtherNames(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Get(IsConstraint) ? [new(ConstraintKind.SchemaScope, element.Id.Name.Qualifier!.Qualifier!.Append(element.Id.Name.Name), IsExclusive: false)] : [];
    }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        TriggerBinder.Bind(statement, context);
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        new TriggerResolver(element, context).Resolve();
    }

    /// <inheritdoc />
    public void Validate(Element element, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        TriggerRules.CheckTable(element, context);
    }

    /// <summary>PostgreSQL adds casts to a condition.</summary>
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(context);
        return ReferenceEquals(definition, Condition) && source.Get(Condition) is { } wanted && target.Get(Condition) is { } current && wanted != current
            ? TriggerCondition.Compare(wanted, source, context.Source, current, target, context.Target) : null;
    }

    /// <summary>The same condition again changes nothing.</summary>
    public bool CanSetAgain(ElementProperty definition) => ReferenceEquals(definition, Condition);

    /// <inheritdoc />
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(before);
        element.Set(Function, new SqlNames(names).InName(RoutineDefinition.Scope, element.Get(Function)))
            .Set(Condition, TriggerCondition.Rewrite(element.Get(Condition), before, names))
            .Set(Columns, [.. element.Get(Columns).OrderBy(column => column.Name.Name, StringComparer.Ordinal)]);
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER TRIGGER {TriggerPlan.NameToSql(element.Id)} RENAME TO {SqlIdentifier.Quote(newId.Name.Name)}", TriggerMessages.PlanRenameTrigger(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        return TriggerPlan.Plan(difference);
    }
}
