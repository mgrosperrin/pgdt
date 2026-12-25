using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Tables;

namespace PGDT.Elements.Types;

/// <summary>An attribute of a composite type.</summary>
public sealed class AttributeKind : IElementKind, IReferenceResolver, ICatalogReader, IElementPlanner, IElementRenamer, INameRewriter
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "attribute";

    /// <summary>The place in the type. Information only: PostgreSQL cannot move an attribute.</summary>
    public static readonly ElementProperty<long?> Position = ElementProperty.Number("position", TypeMessages.AttributePropertyPosition(), PropertyComparison.NotCompared);

    /// <summary>The type, with its length.</summary>
    public static readonly ElementProperty<string?> Type = ElementProperty.Text("type", TypeMessages.AttributePropertyType(), PropertyComparison.TypeName);

    /// <summary>The collation, when it is not the one of the type.</summary>
    public static readonly ElementProperty<string?> Collation = ElementProperty.Text("collation", TypeMessages.AttributePropertyCollation());

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => TypeMessages.AttributeDisplayName();

    /// <summary>For PostgreSQL it is a column, and <c>COMMENT ON COLUMN</c> is for both.</summary>
    public string NameScope => ColumnKind.KindId;

    /// <inheritdoc />
    public ImmutableArray<string> ParentKinds => [CompositeTypeKind.KindId];

    /// <inheritdoc />
    public long GetPlace(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Get(Position) ?? 0;
    }

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Position, Type, Collation];

    /// <inheritdoc />
    public string DocumentationPage => TypeNames.DocumentationPage;

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } = [CatalogQuery.FromFile(typeof(AttributeKind), "attributes.sql", (row, context) =>
    {
        if (context.Find(new(row.GetFieldValue<uint>(3), row.GetFieldValue<uint>(4))) is { } type)
        {
            context.DefineChild(type, IdOf(type.Id.Name, row.GetString(5)), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1), row.GetInt32(2)))
                .Set(Position, row.GetInt32(2))
                .Set(Type, row.GetString(6))
                .Set(Collation, row.IsDBNull(7) ? null : new QualifiedName(row.GetString(7), row.GetString(8)).ToString())
                .Comment = row.IsDBNull(9) ? null : row.GetString(9);
        }
    })];

    /// <summary>The id of an attribute.</summary>
    public static ElementId IdOf(QualifiedName type, string attribute)
    {
        ArgumentNullException.ThrowIfNull(type);
        return new(KindId, type.Append(attribute));
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        TypeNames.Resolve(element, Type, Collation, new(element, table: null, context));
    }

    /// <inheritdoc />
    public bool IsCreatedWithParent(Element child) => true;

    /// <inheritdoc />
    public IEnumerable<Operation> PlanCreatedWithParent(Element child, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(child);
        return child.Comment is null ? [] : [Comment(child)];
    }

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> GetReattached(Element current, Element replaced, bool isBeside, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(replaced);
        return isBeside && (TypeNames.IsAbout(current.Get(Type)!, replaced) || TypeNames.IsCollation(current.Get(Collation), replaced)) ? [Type] : [];
    }

    /// <inheritdoc />
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(before);
        var sql = new SqlNames(names);
        element.Set(Type, sql.InType(element.Get(Type))).Set(Collation, sql.InName("collation", element.Get(Collation)));
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER TYPE {element.Id.Name.Qualifier!.ToSql()} RENAME ATTRIBUTE {SqlIdentifier.Quote(element.Id.Name.Name)} TO {SqlIdentifier.Quote(newId.Name.Name)}", TypeMessages.PlanRenameAttribute(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        var id = difference.Id;
        var (type, name) = ($"ALTER TYPE {id.Name.Qualifier!.ToSql()}", SqlIdentifier.Quote(id.Name.Name));
        switch (difference.Kind)
        {
            case DifferenceKind.Create:
                yield return new(id, OperationKind.Create, $"{type} ADD ATTRIBUTE {Definition(difference.Source!)}", TypeMessages.PlanAddAttribute(id));
                break;
            case DifferenceKind.Drop:
                var columns = TypeNames.FindColumns(context.Target.ParentOf(difference.Target!.Id)!, context);
                yield return new(id, OperationKind.Drop, $"{type} DROP ATTRIBUTE {name}", TypeMessages.PlanDropAttribute(id))
                {
                    DataLoss = columns.IsEmpty ? null : TypeMessages.RiskAttribute(id),
                    DataLossCondition = columns.IsEmpty ? null : string.Join(" OR ", columns.Select(column => ColumnPlan.HasValue(column, "IS DISTINCT FROM NULL"))),
                    DataLossTables = [.. columns.Select(column => column.Id.Name.Qualifier!).Distinct()],
                };
                yield break;
            default:
                if (difference.Find(Type) is not null || difference.Find(Collation) is not null)
                {
                    yield return new(id, OperationKind.Alter, $"{type} ALTER ATTRIBUTE {name} TYPE {TypeOf(difference.Source!)}", TypeMessages.PlanAlterAttribute(id)) { BreaksDependents = true };
                }

                break;
        }

        if (difference.Kind == DifferenceKind.Create ? difference.Source!.Comment is not null : difference.Find(ElementProperty.Comment) is not null)
        {
            yield return Comment(difference.Source!);
        }
    }

    /// <summary>The attributes of a composite type, in their order.</summary>
    internal static IEnumerable<Element> Of(Element type) => type.Children.Where(child => child.Id.Kind == KindId).OrderBy(child => child.Get(Position));

    /// <summary>The attribute as <c>CREATE TYPE</c> and <c>ADD ATTRIBUTE</c> say it.</summary>
    internal static string Definition(Element attribute) => $"{SqlIdentifier.Quote(attribute.Id.Name.Name)} {TypeOf(attribute)}";

    private static string TypeOf(Element attribute) => attribute.Get(Type) + (attribute.Get(Collation) is { } collation ? $" COLLATE {QualifiedName.Parse(collation).ToSql()}" : "");

    private static Operation Comment(Element attribute) => new(
        attribute.Id, OperationKind.Alter, $"COMMENT ON COLUMN {attribute.Id.Name.ToSql()} IS {SqlLiteral.Quote(attribute.Comment)}", TypeMessages.PlanCommentAttribute(attribute.Id));
}
