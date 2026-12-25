using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.TestKit.ToyKinds;

/// <summary>A second kind of relation, so that a name does not tell the kind.</summary>
public sealed class ToyViewKind : IElementKind, IStatementBinder, IReferenceResolver, IElementPlanner, IElementRenamer
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "toy-view";

    /// <summary>The query.</summary>
    public static readonly ElementProperty<string?> Query = ElementProperty.Sql("query", ToyMessages.ToyPropertyQuery());

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => ToyMessages.ToyViewDisplayName();

    /// <inheritdoc />
    public string NameScope => Toy.Relation;

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Query];

    /// <inheritdoc />
    public string DocumentationPage => "concepts.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<ViewStmt>()];

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        var view = (ViewStmt)statement.Statement;
        context.Define(new(KindId, context.QualifyNew(view.View.Schemaname, view.View.Relname)), Toy.NameSpan(statement, view.View.Location))
            .Set(Query, PostgresSqlParser.Instance.Deparse(view.Query.Unwrap()!));
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        foreach (var range in ToyRoutineKind.Nodes<RangeVar>(element.Get(Query)!))
        {
            if (Toy.Find(Toy.NameOf(range), element, context, Toy.Relation) is { } relation)
            {
                context.AddDependency(element.Id, relation, location: element.Origin);

                // The columns too: a change of one of them only breaks the views that use it.
                var names = ToyRoutineKind.Nodes<ColumnRef>(element.Get(Query)!).Select(column => column.Fields[^1].String?.Sval).ToHashSet();
                foreach (var column in context.Symbols.Find(relation)?.Children.Where(child => child.Id.Kind == ToyColumnKind.KindId && names.Contains(child.Id.Name.Name)) ?? [])
                {
                    context.AddDependency(element.Id, column.Id, location: element.Origin);
                }
            }
        }
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId) =>
        [new(newId, OperationKind.Rename, $"ALTER VIEW {element.Id.Name.ToSql()} RENAME TO {SqlIdentifier.Quote(newId.Name.Name)}", ToyMessages.ToyPlanRename(DisplayName, element.Id, newId))];

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context) => difference.Kind == DifferenceKind.Drop
        ? [new(difference.Id, OperationKind.Drop, $"DROP VIEW {difference.Id.Name.ToSql()}", ToyMessages.ToyPlanDrop(DisplayName, difference.Id))]
        : [new(difference.Id, difference.Kind == DifferenceKind.Alter ? OperationKind.Replace : OperationKind.Create,
            $"CREATE {(difference.Kind == DifferenceKind.Alter ? "OR REPLACE " : "")}VIEW {difference.Id.Name.ToSql()} AS {difference.Source!.Get(Query)}", ToyMessages.ToyPlanCreate(DisplayName, difference.Id))];
}

/// <summary>A child of two kinds, created by its own statement. Neither of the two knows about it.</summary>
public sealed class ToyTriggerKind : IElementKind, IStatementBinder, IReferenceResolver, IElementPlanner
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "toy-trigger";

    /// <summary>The function, as written and then with its schema.</summary>
    public static readonly ElementProperty<string?> Function = ElementProperty.Text("function", ToyMessages.ToyPropertyFunction());

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => ToyMessages.ToyTriggerDisplayName();

    /// <inheritdoc />
    public ImmutableArray<string> ParentKinds => [ToyTableKind.KindId, ToyViewKind.KindId];

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Function];

    /// <inheritdoc />
    public string DocumentationPage => "concepts.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<CreateTrigStmt>()];

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        var trigger = (CreateTrigStmt)statement.Statement;
        context.DefineChild(new ElementTarget(Toy.Relation, Toy.NameOf(trigger.Relation)), KindId, trigger.Trigname, statement.Span)
            .Set(Function, new QualifiedName([.. trigger.Funcname.Select(part => part.String.Sval)]).ToString());
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        if (Toy.Find(QualifiedName.Parse(element.Get(Function)!), element, context, ToyRoutineKind.KindId) is { } function)
        {
            element.Set(Function, function.Name.ToString());
            context.AddDependency(element.Id, function, location: element.Origin);
        }
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        var id = difference.Id;
        if (difference.Target is not null)
        {
            yield return new(id, OperationKind.Drop, $"DROP TRIGGER {SqlIdentifier.Quote(id.Name.Name)} ON {id.Name.Qualifier!.ToSql()}",
                ToyMessages.ToyPlanDrop(DisplayName, id));
        }

        if (difference.Source is { } trigger)
        {
            yield return new(id, OperationKind.Create,
                $"CREATE TRIGGER {SqlIdentifier.Quote(id.Name.Name)} AFTER INSERT ON {id.Name.Qualifier!.ToSql()} EXECUTE FUNCTION {trigger.Get(Function)}()",
                ToyMessages.ToyPlanCreate(DisplayName, id));
        }
    }
}

/// <summary>A property of every relation, added without touching their kinds.</summary>
public sealed class ToyOwnerFacet : IElementFacet, IStatementBinder, IElementPlanner
{
    /// <summary>Not compared when the project does not set it.</summary>
    public static readonly ElementProperty<string?> Owner =
        ElementProperty.Text("owner", ToyMessages.ToyPropertyOwner(), absence: PropertyAbsence.Unmanaged);

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Owner];

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.OfAlterTable(ObjectType.ObjectTable, AlterTableType.AtChangeOwner)];

    /// <inheritdoc />
    public bool AppliesTo(IElementKind kind) => kind is ToyTableKind or ToyViewKind;

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        var alter = (AlterTableStmt)statement.Statement;
        context.Supplement(new(Toy.Relation, Toy.NameOf(alter.Relation)), Toy.NameSpan(statement, alter.Relation.Location)).Set(
            Owner, alter.Cmds.Select(node => node.AlterTableCmd).First(command => command.Subtype == AlterTableType.AtChangeOwner).Newowner.Rolename);
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context) =>
        [new(difference.Id, OperationKind.Alter, $"ALTER TABLE {difference.Id.Name.ToSql()} OWNER TO {SqlIdentifier.Quote(difference.Source!.Get(Owner)!)}", ToyMessages.ToyPlanOwner(difference.Id))];
}

/// <summary>A property of columns that their kind does not know about.</summary>
public sealed class ToyStorageFacet : IElementFacet, IStatementBinder, IElementPlanner
{
    /// <summary>Not compared when the project does not set it.</summary>
    public static readonly ElementProperty<string?> Storage =
        ElementProperty.Text("storage", ToyMessages.ToyPropertyStorage(), absence: PropertyAbsence.Unmanaged);

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Storage];

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.OfAlterTable(ObjectType.ObjectTable, AlterTableType.AtSetStorage)];

    /// <inheritdoc />
    public bool AppliesTo(IElementKind kind) => kind is ToyColumnKind;

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        var alter = (AlterTableStmt)statement.Statement;
        foreach (var command in alter.Cmds.Select(node => node.AlterTableCmd).Where(command => command.Subtype == AlterTableType.AtSetStorage))
        {
            var column = new ElementTarget(ToyColumnKind.KindId, new(command.Name), Parent: new(Toy.Relation, Toy.NameOf(alter.Relation)));
            context.Supplement(column, statement.Span).Set(Storage, command.Def.String.Sval);
        }
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context) =>
        [new(difference.Id, OperationKind.Alter, $"ALTER TABLE {difference.Id.Name.Qualifier!.ToSql()} ALTER COLUMN {SqlIdentifier.Quote(difference.Id.Name.Name)} SET STORAGE {difference.Source!.Get(Storage)}", ToyMessages.ToyPlanStorage(difference.Id))];
}
