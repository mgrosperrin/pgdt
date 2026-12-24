using System.Collections.Immutable;
using System.Globalization;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.TestKit.ToyKinds;

/// <summary>
/// A table-like kind: children, a sequence that comes for free, references to other kinds, and changes that are
/// possible in place or not.
/// </summary>
public sealed class ToyTableKind
    : IStatementBinder, IImplicitElementSource, IElementValidator, ICatalogReader, IElementPlanner, IItemTemplateSource
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "toy-table";

    /// <summary>Can change in place.</summary>
    public static readonly ElementProperty<bool> IsUnlogged = ElementProperty.Flag("isUnlogged", ToyMessages.ToyPropertyUnlogged());

    /// <summary>Cannot change in place.</summary>
    public static readonly ElementProperty<string?> PartitionKey =
        ElementProperty.Text("partitionKey", ToyMessages.ToyPropertyPartitionKey());

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => ToyMessages.ToyTableDisplayName();

    /// <inheritdoc />
    public string NameScope => Toy.Relation;

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [IsUnlogged, PartitionKey];

    /// <inheritdoc />
    public string DocumentationPage => "concepts.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements =>
        [StatementShape.Of<CreateStmt>(), StatementShape.Of<CommentStmt>(ObjectType.ObjectTable)];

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
        if (statement.Statement is CreateStmt create)
        {
            BindCreate(create, statement, context);
        }
        else if (statement.Statement is CommentStmt comment)
        {
            var name = new QualifiedName([.. comment.Object.List.Items.Select(item => item.String.Sval)]);
            context.Supplement(new(Toy.Relation, name), statement.Span).Comment = comment.Comment;
        }
    }

    /// <inheritdoc />
    public IEnumerable<ElementBuilder> GetImplicitElements(Element element, NamingContext context) => element.Children
        .Where(child => child.Id.Kind == ToyColumnKind.KindId && child.Get(ToyColumnKind.IsSerial))
        .Select(column => new ElementBuilder(new(
            ToySequenceKind.KindId,
            Toy.FreeName(element.Id.Name.Qualifier!, $"{element.Id.Name.Name}_{column.Id.Name.Name}_seq", Toy.Relation, context)))
        {
            ImpliedBy = column.Id,
            Origin = column.Origin,
        }.Set(ToySequenceKind.OwnedBy, column.Id));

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
        var mustRecreate = difference.Find(PartitionKey) is not null;
        var reason = mustRecreate ? ToyMessages.ToyPlanPartitionKeyChanged() : null;
        if (difference.Target is { } old && (mustRecreate || difference.Kind == DifferenceKind.Drop))
        {
            yield return new(id, OperationKind.Drop, $"DROP TABLE {old.Id.Name.ToSql()}", ToyMessages.ToyPlanDrop(DisplayName, id))
            {
                DataLoss = ToyMessages.ToyDataLossRows(id),
                Reason = reason,
            };
        }

        if (difference.Source is { } table && (mustRecreate || difference.Kind == DifferenceKind.Create))
        {
            var columns = table.Children
                .Where(child => child.Id.Kind == ToyColumnKind.KindId)
                .OrderBy(column => column.Get(ToyColumnKind.Position))
                .Select(ToyColumnKind.Definition);
            var key = table.Get(PartitionKey) is { } partitionKey ? $" PARTITION BY {partitionKey}" : "";
            yield return new(id, OperationKind.Create,
                $"CREATE {(table.Get(IsUnlogged) ? "UNLOGGED " : "")}TABLE {id.Name.ToSql()} ({string.Join(", ", columns)}){key}",
                ToyMessages.ToyPlanCreate(DisplayName, id))
            {
                Reason = reason,
            };
        }
        else if (difference.Kind == DifferenceKind.Alter)
        {
            if (difference.RenamedFrom is { } oldId)
            {
                yield return new(id, OperationKind.Rename, $"ALTER TABLE {oldId.Name.ToSql()} RENAME TO {SqlIdentifier.Quote(id.Name.Name)}",
                    ToyMessages.ToyPlanRename(DisplayName, oldId, id));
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

    private static void BindCreate(CreateStmt create, ParsedStatement statement, BindingContext context)
    {
        var table = context.Define(new(KindId, context.QualifyNew(create.Relation.Schemaname, create.Relation.Relname)), Toy.NameSpan(statement, create.Relation.Location));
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
        var column = context.DefineChild(table, Toy.Column(table.Id, definition.Colname), Toy.NameSpan(statement, definition.Location));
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
        var isUnnamed = constraint.Conname.Length == 0;
        var name = isUnnamed ? string.Create(CultureInfo.InvariantCulture, $"?{table.Children.Count:D4}") : constraint.Conname;
        var key = context.DefineChild(table, new(ToyForeignKeyKind.KindId, table.Id.Name.Append(name)), Toy.NameSpan(statement, constraint.Pktable.Location));
        key.IsNameGenerated = isUnnamed;
        key.Set(ToyForeignKeyKind.Columns, columns).Set(ToyForeignKeyKind.WrittenReference, Toy.NameOf(constraint.Pktable).ToString());
    }
}
