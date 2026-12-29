using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Routines;
using PGDT.Elements.Triggers;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.EventTriggers;

/// <summary>What runs a function when the structure of the database changes. It belongs to the database.</summary>
/// <remarks>
/// It also runs for the changes of a deployment. A new one comes after all the others, and one that goes away leaves before them.
/// </remarks>
public sealed class EventTriggerKind : DefinedObjectKind, IReferenceResolver, INameRewriter
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "event-trigger";

    private const string Login = "login";

    /// <summary>PGDT2076: a function that an event trigger cannot call.</summary>
    public static readonly DiagnosticDescriptor NotEventTriggerFunction = new("PGDT2076", DiagnosticSeverity.Error);

    /// <summary>The event, such as <c>ddl_command_end</c>.</summary>
    public static readonly ElementProperty<string?> Event = ElementProperty.Text("event", EventTriggerMessages.EventTriggerPropertyEvent());

    /// <summary>The commands that make it run, such as <c>CREATE TABLE</c>, in alphabetical order; empty: all of them.</summary>
    public static readonly ElementProperty<ImmutableArray<string>> Tags = ElementProperty.TextList("tags", EventTriggerMessages.EventTriggerPropertyTags());

    /// <summary>The complete name of the function.</summary>
    public static readonly ElementProperty<string?> Function = ElementProperty.Text("function", EventTriggerMessages.EventTriggerPropertyFunction());

    /// <summary>When PostgreSQL uses it, as for <see cref="TriggerKind.State"/>.</summary>
    public static readonly ElementProperty<string?> State = ElementProperty.Text("state", EventTriggerMessages.EventTriggerPropertyState());

    private static readonly ImmutableArray<string> Events = ["ddl_command_start", "ddl_command_end", "sql_drop", "table_rewrite", Login];

    private static readonly QualifiedName ReturnType = new(CatalogPack.SystemSchema, "event_trigger");

    /// <inheritdoc />
    public override string Id => KindId;

    /// <inheritdoc />
    public override Message DisplayName => EventTriggerMessages.EventTriggerDisplayName();

    /// <inheritdoc />
    public override ImmutableArray<ElementProperty> Properties => [Event, Tags, Function, State];

    /// <inheritdoc />
    public override string DocumentationPage => "objects/event-triggers.md";

    /// <inheritdoc />
    public override ImmutableArray<StatementShape> Statements =>
        [StatementShape.Of<CreateEventTrigStmt>(), StatementShape.Of<AlterEventTrigStmt>(), StatementShape.Of<CommentStmt>(ObjectType.ObjectEventTrigger)];

    /// <inheritdoc />
    protected override string Statement => "EVENT TRIGGER";

    /// <inheritdoc />
    public override ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(EventTriggerKind), "event-triggers.sql", (row, context) =>
            context.Define(IdOf(row.GetString(2)), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
                .Set(Event, row.GetString(3))
                .Set(Tags, row.IsDBNull(4) ? [] : InOrder(row.GetFieldValue<string[]>(4)))
                .Set(Function, new QualifiedName(row.GetString(5), row.GetString(6)).ToString())
                .Set(State, StateOf(row.GetString(7)))
                .Comment = row.IsDBNull(8) ? null : row.GetString(8)),
    ];

    /// <summary>The id of an event trigger.</summary>
    public static ElementId IdOf(string name) => new(KindId, new QualifiedName(name));

    private static string? StateOf(string letter) => letter switch { "D" => TriggerKind.Disabled, "R" => TriggerKind.Replica, "A" => TriggerKind.Always, _ => null };

    private static ImmutableArray<string> InOrder(IEnumerable<string> tags) => [.. tags.Select(tag => tag.ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal)];

    /// <inheritdoc />
    protected override void BindDefinition(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var span = statement.GetNameSpanAfter("TRIGGER");
        if (statement.Statement is AlterEventTrigStmt alter)
        {
            context.Supplement(new(KindId, new(alter.Trigname)), span).Set(State, StateOf(alter.Tgenabled));
            return;
        }

        var create = (CreateEventTrigStmt)statement.Statement;
        var trigger = context.Define(IdOf(create.Trigname), span);
        var filters = create.Whenclause.Select(node => node.DefElem).ToList();
        trigger.Set(Event, create.Eventname)
            .Set(Function, new QualifiedName([.. create.Funcname.Select(part => part.String.Sval)]).ToString())
            .Set(Tags, InOrder(filters.SelectMany(filter => filter.Arg.List.Items).Select(item => item.String.Sval)));
        if (!Events.Contains(create.Eventname))
        {
            Report(EventTriggerMessages.ReasonUnknownEvent(create.Eventname));
        }
        else if (create.Eventname == Login)
        {
            UnsupportedClause.RequireVersion(17, "ON login", statement.Span.Start, statement, context);
        }

        if (filters.Find(filter => filter.Defname != "tag") is { } unknown)
        {
            Report(EventTriggerMessages.ReasonUnknownFilter(unknown.Defname), unknown.Location);
        }
        else if (filters.Count > 1)
        {
            Report(EventTriggerMessages.ReasonFilterTwice(), filters[1].Location);
        }
        else if (filters.Count == 1 && create.Eventname == Login)
        {
            Report(EventTriggerMessages.ReasonLoginFilter(), filters[0].Location);
        }

        void Report(Message reason, int location = -1) => context.Diagnostics.Add(new(
            ObjectDefinition.WrongOption, context.Locate(location < 0 ? span : statement.GetTokenSpan(location) ?? span), ElementMessages.PGDT1062(trigger.Id, DisplayName, reason)));
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        if (element.Get(Function) is not { } written)
        {
            return;
        }

        var (name, function) = FunctionLink.Resolve(written, [], element, context, isExact: true);
        element.Set(Function, name);
        if (function is not null && !ReturnType.Equals(function.Returns))
        {
            context.Diagnostics.Add(new(NotEventTriggerFunction, element.Origin,
                EventTriggerMessages.PGDT2076(element.Id, function.Name, function.Returns is { } type ? SqlTypeNames.ToDisplay(type) : "void")));
        }
    }

    /// <inheritdoc />
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.Set(Function, FunctionLink.Rewrite(element.Get(Function), before, names));
    }

    /// <inheritdoc />
    protected override bool CanAlter(ElementProperty definition, Difference difference) => ReferenceEquals(definition, State);

    /// <inheritdoc />
    public override IEnumerable<Operation> Plan(Difference difference, PlanningContext context) =>
        base.Plan(difference, context).Select(operation => operation with { Phase = operation.Kind == OperationKind.Drop ? OperationPhase.Early : OperationPhase.Late });

    /// <inheritdoc />
    protected override IEnumerable<string> GetDefinition(Element element, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        var tags = element.Get(Tags);
        var filter = tags.IsEmpty ? "" : $"\nWHEN TAG IN ({string.Join(", ", tags.Select(SqlLiteral.Quote))})";
        yield return $"CREATE EVENT TRIGGER {NameOf(element)} ON {SqlIdentifier.Quote(element.Get(Event)!)}{filter}\nEXECUTE FUNCTION {QualifiedName.Parse(element.Get(Function)!).ToSql()}()";
        if (element.Get(State) is not null)
        {
            yield return SetState(element);
        }
    }

    /// <inheritdoc />
    protected override IEnumerable<string> GetChanges(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        return difference.Find(State) is null ? [] : [SetState(difference.Source!)];
    }

    private string SetState(Element element) =>
        $"ALTER EVENT TRIGGER {NameOf(element)} {element.Get(State) switch { TriggerKind.Disabled => "DISABLE", TriggerKind.Replica => "ENABLE REPLICA", TriggerKind.Always => "ENABLE ALWAYS", _ => "ENABLE" }}";
}
