using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.TestKit.ToyKinds;

/// <summary>A child kind with its own reader, comparison and planner.</summary>
public sealed class ToyColumnKind : IElementKind, IStatementBinder, IReferenceResolver, ICatalogReader, IPropertyComparer, IElementPlanner, IElementRenamer
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "toy-column";

    /// <summary>Information only: PostgreSQL cannot move a column.</summary>
    public static readonly ElementProperty<long?> Position =
        ElementProperty.Number("position", ToyMessages.ToyPropertyPosition(), PropertyComparison.NotCompared);

    /// <summary>Compared by the kind itself.</summary>
    public static readonly ElementProperty<string?> Type = ElementProperty.Text("type", ToyMessages.ToyPropertyType());

    /// <summary>Whether NULL is refused.</summary>
    public static readonly ElementProperty<bool> IsNotNull = ElementProperty.Flag("isNotNull", ToyMessages.ToyPropertyNotNull());

    /// <summary>Whether a sequence comes with the column.</summary>
    public static readonly ElementProperty<bool> IsSerial = ElementProperty.Flag("isSerial", ToyMessages.ToyPropertySerial());

    /// <summary>An expression.</summary>
    public static readonly ElementProperty<string?> Default = ElementProperty.Sql("default", ToyMessages.ToyPropertyDefault());

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => ToyMessages.ToyColumnDisplayName();

    /// <inheritdoc />
    public ImmutableArray<string> ParentKinds => [ToyTableKind.KindId];

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Position, Type, IsNotNull, IsSerial, Default];

    /// <inheritdoc />
    public string DocumentationPage => "concepts.md";

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries =>
    [
        Query("", maximumVersion: 17),

        // PostgreSQL 18 adds virtual generated columns: a query can depend on the version.
        Query("AND a.attgenerated <> 'v'", minimumVersion: 18),
    ];

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<CommentStmt>(ObjectType.ObjectColumn)];

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        var comment = (CommentStmt)statement.Statement;
        ImmutableArray<string> parts = [.. comment.Object.List.Items.Select(item => item.String.Sval)];
        var relation = new ElementTarget(Toy.Relation, new(parts[..^1]));
        context.Supplement(new(KindId, new(parts[^1]), Parent: relation), statement.Span).Comment = comment.Comment;
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        foreach (var name in element.Get(Default) is { } expression ? ToyRoutineKind.CalledRoutines($"SELECT {expression}") : [])
        {
            if (Toy.Find(name, element, context, ToyRoutineKind.KindId) is { } routine)
            {
                context.AddDependency(element.Id, routine, location: element.Origin);
            }
        }
    }

    /// <inheritdoc />
    public bool IsCreatedWithParent(Element child) => true;

    /// <inheritdoc />
    public IEnumerable<Operation> PlanCreatedWithParent(Element child, PlanningContext context) =>
        child.Comment is null ? [] : [PlanComment(child)];

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId) =>
        [new(newId, OperationKind.Rename, $"ALTER TABLE {element.Id.Name.Qualifier!.ToSql()} RENAME COLUMN {SqlIdentifier.Quote(element.Id.Name.Name)} TO {SqlIdentifier.Quote(newId.Name.Name)}", ToyMessages.ToyPlanRename(DisplayName, element.Id, newId))];

    /// <inheritdoc />
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context) =>
        ReferenceEquals(definition, Type) && source.Get(Type) == "decimal" && target.Get(Type) == "numeric"
            ? ComparisonResult.Equal
            : null;

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        var id = difference.Id;
        var alter = $"ALTER TABLE {id.Name.Qualifier!.ToSql()}";
        var column = SqlIdentifier.Quote(id.Name.Name);
        switch (difference.Kind)
        {
            case DifferenceKind.Create:
                yield return new(id, OperationKind.Create, $"{alter} ADD COLUMN {Definition(difference.Source!)}",
                    ToyMessages.ToyPlanCreate(DisplayName, id));
                foreach (var operation in PlanCreatedWithParent(difference.Source!, context))
                {
                    yield return operation;
                }

                break;
            case DifferenceKind.Drop when context.Options.Get(Toy.DropColumns):
                yield return new(id, OperationKind.Drop, $"{alter} DROP COLUMN {column}", ToyMessages.ToyPlanDrop(DisplayName, id))
                {
                    DataLoss = ToyMessages.ToyDataLossValues(id),
                };
                break;
            case DifferenceKind.Alter when difference.Find(Type) is not null:
                yield return new(id, OperationKind.Alter, $"{alter} ALTER COLUMN {column} TYPE {difference.Source!.Get(Type)}",
                    ToyMessages.ToyPlanAlter(DisplayName, id))
                {
                    RequiresExclusiveLock = true,
                    BreaksDependents = true,
                };
                break;
        }

        if (difference.Find(ElementProperty.Comment) is not null)
        {
            yield return PlanComment(difference.Source!);
        }
    }

    private static Operation PlanComment(Element column) => new(column.Id, OperationKind.Alter,
        $"COMMENT ON COLUMN {column.Id.Name.ToSql()} IS {(column.Comment is null ? "NULL" : $"'{column.Comment}'")}", ToyMessages.ToyPlanComment(column.Id));

    internal static string Definition(Element column) =>
        $"{SqlIdentifier.Quote(column.Id.Name.Name)} {(column.Get(IsSerial) ? "serial" : column.Get(Type))}"
        + (column.Get(Default) is { } expression ? $" DEFAULT {expression}" : "")
        + (column.Get(IsNotNull) ? " NOT NULL" : "");

    private static CatalogQuery Query(string filter, int minimumVersion = 15, int maximumVersion = 19) => new(
        $"""
        SELECT 'pg_catalog.pg_class'::pg_catalog.regclass::oid, a.attrelid, a.attnum::int, a.attname,
               pg_catalog.format_type(a.atttypid, a.atttypmod), a.attnotnull, pg_catalog.pg_get_expr(d.adbin, d.adrelid)
        FROM pg_catalog.pg_attribute a
        LEFT JOIN pg_catalog.pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
        WHERE a.attnum > 0 AND NOT a.attisdropped {filter}
        """,
        (row, context) =>
        {
            var address = new CatalogAddress(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1));
            if (context.Find(address) is { } table)
            {
                context.DefineChild(table, Toy.Column(table.Id, row.GetString(3)), address with { SubId = row.GetInt32(2) })
                    .Set(Position, row.GetInt32(2))
                    .Set(Type, row.GetString(4))
                    .Set(IsNotNull, row.GetBoolean(5))
                    .Set(Default, row.IsDBNull(6) ? null : row.GetString(6));
            }
        },
        minimumVersion,
        maximumVersion);
}

/// <summary>A child kind that is created after everything else, so that two tables can reference each other.</summary>
public sealed class ToyForeignKeyKind : INameGenerator, IReferenceResolver, IElementPlanner
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "toy-foreign-key";

    /// <summary>The columns.</summary>
    public static readonly ElementProperty<ImmutableArray<string>> Columns =
        ElementProperty.TextList("columns", ToyMessages.ToyPropertyColumns());

    /// <summary>The other table.</summary>
    public static readonly ElementProperty<ElementId?> References =
        ElementProperty.Reference("references", ToyMessages.ToyPropertyReferences());

    /// <summary>The name of the other table as written, until it is resolved.</summary>
    public static readonly ElementProperty<string?> WrittenReference =
        ElementProperty.Text("writtenReference", ToyMessages.ToyPropertyReferences(), PropertyComparison.NotCompared);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => ToyMessages.ToyForeignKeyDisplayName();

    /// <inheritdoc />
    public ImmutableArray<string> ParentKinds => [ToyTableKind.KindId];

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Columns, References, WrittenReference];

    /// <inheritdoc />
    public QualifiedName GenerateName(Element element, Element? parent, NamingContext context) =>
        Toy.FreeName(parent!.Id.Name, $"{parent.Id.Name.Name}_{string.Join('_', element.Get(Columns))}_fkey", KindId, context);

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        var name = QualifiedName.Parse(element.Get(WrittenReference)!);
        element.Set(WrittenReference, null);
        if (Toy.Find(name, element, context, Toy.Relation) is { } table)
        {
            element.Set(References, table);
            context.AddDependency(element.Id, table, isBreakable: true, location: element.Origin);
        }

        foreach (var column in element.Get(Columns))
        {
            context.AddDependency(element.Id, new(ToyColumnKind.KindId, element.Id.Name.Qualifier!.Append(column)), location: element.Origin);
        }
    }

    /// <inheritdoc />
    public bool IsDroppedWithParent(Element child) => false;

    /// <inheritdoc />
    public string DocumentationPage => "concepts.md";

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        // Nothing of a foreign key can change in place.
        var id = difference.Id;
        if (difference.Target is { } old)
        {
            yield return new(id, OperationKind.Drop,
                $"ALTER TABLE {old.Id.Name.Qualifier!.ToSql()} DROP CONSTRAINT {SqlIdentifier.Quote(old.Id.Name.Name)}",
                ToyMessages.ToyPlanDrop(DisplayName, id))
            {
                Phase = OperationPhase.Early,
            };
        }

        if (difference.Source is { } key)
        {
            yield return new(id, OperationKind.Create,
                $"ALTER TABLE {id.Name.Qualifier!.ToSql()} ADD CONSTRAINT {SqlIdentifier.Quote(id.Name.Name)} FOREIGN KEY "
                + $"({string.Join(", ", key.Get(Columns).Select(SqlIdentifier.Quote))}) REFERENCES {key.Get(References)!.Name.ToSql()}",
                ToyMessages.ToyPlanCreate(DisplayName, id))
            {
                Phase = OperationPhase.References,
            };
        }
    }
}

/// <summary>A kind whose elements come with others.</summary>
public sealed class ToySequenceKind : IElementKind, IReferenceResolver
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "toy-sequence";

    /// <summary>The column that the sequence disappears with.</summary>
    public static readonly ElementProperty<ElementId?> OwnedBy = ElementProperty.Reference("ownedBy", ToyMessages.ToyPropertyOwnedBy());

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => ToyMessages.ToySequenceDisplayName();

    /// <inheritdoc />
    public string NameScope => Toy.Relation;

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [OwnedBy];

    /// <inheritdoc />
    public string DocumentationPage => "concepts.md";

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        if (element.Get(OwnedBy) is { } column)
        {
            context.AddDependency(element.Id, column, DependencyKind.Automatic, location: element.Origin);
        }
    }
}
