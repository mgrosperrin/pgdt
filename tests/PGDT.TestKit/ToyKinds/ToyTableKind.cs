using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.TestKit.ToyKinds;

/// <summary>
/// A table-like kind: children, a sequence that comes for free, references to other kinds, and changes that are
/// possible in place or not.
/// </summary>
public sealed class ToyTableKind
    : IStatementBinder, IImplicitElementSource, IReferenceResolver, IElementValidator, ICatalogReader, IElementPlanner, IItemTemplateSource
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "toy-table";

    /// <summary>Can change in place.</summary>
    public static readonly ElementProperty<bool> IsUnlogged = ElementProperty.Flag("isUnlogged", ToyMessages.ToyPropertyUnlogged());

    /// <summary>Not compared when the project does not set it.</summary>
    public static readonly ElementProperty<string?> Owner =
        ElementProperty.Text("owner", ToyMessages.ToyPropertyOwner(), absence: PropertyAbsence.Unmanaged);

    /// <summary>Cannot change in place.</summary>
    public static readonly ElementProperty<string?> PartitionKey =
        ElementProperty.Text("partitionKey", ToyMessages.ToyPropertyPartitionKey());

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => ToyMessages.ToyTableDisplayName();

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [IsUnlogged, Owner, PartitionKey];

    /// <inheritdoc />
    public string DocumentationPage => "concepts.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements =>
    [
        StatementShape.Of<CreateStmt>(),
        StatementShape.Of<AlterTableStmt>(ObjectType.ObjectTable),
        StatementShape.Of<CommentStmt>(ObjectType.ObjectTable),
        StatementShape.Of<CommentStmt>(ObjectType.ObjectColumn),
    ];

    /// <inheritdoc />
    public ImmutableArray<ItemTemplate> Templates =>
        [new("table", ToyMessages.ToyTemplateTable(), "CREATE TABLE $schema$.$name$ (\n    id integer NOT NULL\n);\n")];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries =>
    [
        new("""
            SELECT 'pg_catalog.pg_class'::pg_catalog.regclass::oid, c.oid, n.nspname, c.relname, c.relpersistence = 'u',
                   pg_catalog.obj_description(c.oid, 'pg_class')
            FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind = 'r' AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
            """,
            (row, context) =>
            {
                var table = context.Define(
                    Toy.Table(row.GetString(2), row.GetString(3)),
                    new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)));
                table.Set(IsUnlogged, row.GetBoolean(4));
                table.Comment = row.IsDBNull(5) ? null : row.GetString(5);
            }),
    ];

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        switch (statement.Statement)
        {
            case CreateStmt create:
                BindCreate(create, statement, context);
                break;
            case AlterTableStmt alter:
                var altered = context.Supplement(TableId(alter.Relation, context), NameSpan(statement, alter.Relation.Location));
                foreach (var command in alter.Cmds.Select(node => node.AlterTableCmd).Where(command => command.Subtype == AlterTableType.AtChangeOwner))
                {
                    altered.Set(Owner, command.Newowner.Rolename);
                }

                break;
            case CommentStmt comment:
                ImmutableArray<string> parts = [.. comment.Object.List.Items.Select(item => item.String.Sval)];
                var isColumn = comment.Objtype == ObjectType.ObjectColumn;
                var tableParts = isColumn ? parts[..^1] : parts;
                var tableId = new ElementId(KindId, tableParts.Length == 1 ? context.QualifyNew(null, tableParts[0]) : new(tableParts));
                (isColumn
                    ? context.Supplement(Toy.Column(tableId, parts[^1]), statement.Span, tableId)
                    : context.Supplement(tableId, statement.Span)).Comment = comment.Comment;
                break;
        }
    }

    /// <inheritdoc />
    public IEnumerable<ElementBuilder> GetImplicitElements(Element element) => element.Children
        .Where(child => child.Id.Kind == ToyColumnKind.KindId && child.Get(ToyColumnKind.IsSerial))
        .Select(column => new ElementBuilder(new(
            ToySequenceKind.KindId,
            element.Id.Name.Qualifier!.Append($"{element.Id.Name.Name}_{column.Id.Name.Name}_seq")))
        {
            ImpliedBy = column.Id,
            Origin = column.Origin,
        }.Set(ToySequenceKind.OwnedBy, column.Id));

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        foreach (var child in element.Children)
        {
            if (child.Id.Kind == ToyForeignKeyKind.KindId)
            {
                var name = QualifiedName.Parse(child.Get(ToyForeignKeyKind.WrittenReference)!);
                child.Set(ToyForeignKeyKind.WrittenReference, null);
                if (Find(name, child, context, KindId) is { } table)
                {
                    child.Set(ToyForeignKeyKind.References, table);
                    context.AddDependency(child.Id, table, isBreakable: true, location: child.Origin);
                }
            }
            else if (child.Get(ToyColumnKind.Default) is { } expression)
            {
                foreach (var name in ToyRoutineKind.CalledRoutines($"SELECT {expression}"))
                {
                    if (Find(name, child, context, ToyRoutineKind.KindId) is { } routine)
                    {
                        context.AddDependency(child.Id, routine, location: child.Origin);
                    }
                }
            }
        }
    }

    /// <inheritdoc />
    public void Validate(Element element, ValidationContext context)
    {
        if (!element.Children.Any(child => child.Id.Kind == ToyColumnKind.KindId))
        {
            context.Diagnostics.Add(new(Toy.EmptyTable, element.Origin, ToyMessages.PGDT9001(element.Id)));
        }
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        var id = difference.Id;
        return difference.Kind switch
        {
            DifferenceKind.Create => Create(difference.Source!, context, reason: null),
            DifferenceKind.Drop => Drop(difference.Target!, context, reason: null),
            _ when difference.Find(PartitionKey) is not null =>
            [
                .. Drop(difference.Target!, context, ToyMessages.ToyPlanPartitionKeyChanged()),
                .. Create(difference.Source!, context, ToyMessages.ToyPlanPartitionKeyChanged()),
            ],
            _ => Alter(),
        };

        IEnumerable<Operation> Alter()
        {
            if (difference.RenamedFrom is { } old)
            {
                yield return new(id, OperationKind.Rename, $"ALTER TABLE {old.Name.ToSql()} RENAME TO {SqlIdentifier.Quote(id.Name.Name)}",
                    ToyMessages.ToyPlanRename(DisplayName, old, id));
            }

            foreach (var child in difference.Children)
            {
                foreach (var operation in context.Plan(child))
                {
                    yield return operation;
                }
            }

            if (difference.Find(IsUnlogged) is not null)
            {
                yield return new(id, OperationKind.Alter,
                    $"ALTER TABLE {id.Name.ToSql()} SET {(difference.Source!.Get(IsUnlogged) ? "UNLOGGED" : "LOGGED")}",
                    ToyMessages.ToyPlanAlter(DisplayName, id))
                {
                    RequiresExclusiveLock = true,
                };
            }
        }
    }

    private static IEnumerable<Operation> Create(Element table, PlanningContext context, Message? reason)
    {
        var columns = table.Children
            .Where(child => child.Id.Kind == ToyColumnKind.KindId)
            .OrderBy(column => column.Get(ToyColumnKind.Position))
            .Select(ToyColumnKind.Definition);
        var key = table.Get(PartitionKey) is { } partitionKey ? $" PARTITION BY {partitionKey}" : "";
        yield return new(table.Id, OperationKind.Create,
            $"CREATE {(table.Get(IsUnlogged) ? "UNLOGGED " : "")}TABLE {table.Id.Name.ToSql()} ({string.Join(", ", columns)}){key}",
            ToyMessages.ToyPlanCreate(ToyMessages.ToyTableDisplayName(), table.Id))
        {
            Reason = reason,
        };

        foreach (var operation in ForeignKeys(table).SelectMany(key => context.Plan(new(DifferenceKind.Create, key, null, [], []))))
        {
            yield return operation;
        }
    }

    private static IEnumerable<Operation> Drop(Element table, PlanningContext context, Message? reason) =>
    [
        .. ForeignKeys(table).SelectMany(key => context.Plan(new(DifferenceKind.Drop, null, key, [], []))),
        new(table.Id, OperationKind.Drop, $"DROP TABLE {table.Id.Name.ToSql()}",
            ToyMessages.ToyPlanDrop(ToyMessages.ToyTableDisplayName(), table.Id))
        {
            DataLoss = ToyMessages.ToyDataLossRows(table.Id),
            Reason = reason,
        },
    ];

    private static IEnumerable<Element> ForeignKeys(Element table) =>
        table.Children.Where(child => child.Id.Kind == ToyForeignKeyKind.KindId);

    private static void BindCreate(CreateStmt create, ParsedStatement statement, BindingContext context)
    {
        var table = context.Define(TableId(create.Relation, context), NameSpan(statement, create.Relation.Location));
        table.Set(IsUnlogged, create.Relation.Relpersistence == "u");
        if (create.Partspec is { } partition)
        {
            table.Set(PartitionKey, $"RANGE ({string.Join(", ", partition.PartParams.Select(node => SqlIdentifier.Quote(node.PartitionElem.Name)))})");
        }

        foreach (var node in create.TableElts)
        {
            if (node.ColumnDef is { } column)
            {
                BindColumn(table, column, statement, context);
            }
            else if (node.Constraint is { Contype: ConstrType.ConstrForeign } key)
            {
                BindForeignKey(table, key, [.. key.FkAttrs.Select(attribute => attribute.String.Sval)], statement, context);
            }
        }
    }

    private static void BindColumn(ElementBuilder table, ColumnDef definition, ParsedStatement statement, BindingContext context)
    {
        var type = Toy.TypeText(definition.TypeName);
        var column = context.DefineChild(table, Toy.Column(table.Id, definition.Colname), NameSpan(statement, definition.Location));
        column
            .Set(ToyColumnKind.Position, table.Children.Count(child => child.Id.Kind == ToyColumnKind.KindId))
            .Set(ToyColumnKind.IsSerial, type == "serial")
            .Set(ToyColumnKind.Type, type == "serial" ? "integer" : type);

        foreach (var constraint in definition.Constraints.Select(node => node.Constraint))
        {
            switch (constraint.Contype)
            {
                case ConstrType.ConstrNotnull:
                    column.Set(ToyColumnKind.IsNotNull, true);
                    break;
                case ConstrType.ConstrDefault:
                    column.Set(ToyColumnKind.Default, PostgresSqlParser.Instance.Deparse(constraint.RawExpr.Unwrap()!));
                    break;
                case ConstrType.ConstrForeign:
                    BindForeignKey(table, constraint, [definition.Colname], statement, context);
                    break;
            }
        }
    }

    private static void BindForeignKey(
        ElementBuilder table, Constraint constraint, ImmutableArray<string> columns, ParsedStatement statement, BindingContext context)
    {
        var name = constraint.Conname.Length > 0 ? constraint.Conname : $"{table.Id.Name.Name}_{string.Join('_', columns)}_fkey";
        context.DefineChild(table, new(ToyForeignKeyKind.KindId, table.Id.Name.Append(name)), NameSpan(statement, constraint.Pktable.Location))
            .Set(ToyForeignKeyKind.Columns, columns)
            .Set(ToyForeignKeyKind.WrittenReference, Toy.NameOf(constraint.Pktable).ToString());
    }

    private static ElementId? Find(QualifiedName name, ElementBuilder element, ResolutionContext context, string kind)
    {
        var found = context.Find(name, kind);
        if (found.IsEmpty)
        {
            context.Diagnostics.Add(new(Toy.UnknownName, element.Origin, Toy.UnknownNameMessage(name)));
            return null;
        }

        return found[0];
    }

    private static ElementId TableId(RangeVar range, BindingContext context) =>
        new(KindId, context.QualifyNew(range.Schemaname, range.Relname));

    private static TextSpan NameSpan(ParsedStatement statement, int location) => statement.GetNameSpan(location) ?? statement.Span;
}
