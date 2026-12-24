using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Types;

/// <summary>A type with attributes, which are its children, as the columns of a table.</summary>
public sealed class CompositeTypeKind : IElementKind, IStatementBinder, ICatalogReader, IElementPlanner
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "composite-type";

    /// <summary>PGDT1041: two attributes with the same name.</summary>
    public static readonly DiagnosticDescriptor RepeatedAttribute = new("PGDT1041", DiagnosticSeverity.Error);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => TypeMessages.CompositeDisplayName();

    /// <inheritdoc />
    public string NameScope => TypeNames.Scope;

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [];

    /// <inheritdoc />
    public string DocumentationPage => TypeNames.DocumentationPage;

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<CompositeTypeStmt>()];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(CompositeTypeKind), "composite-types.sql", (row, context) =>
            context.Define(IdOf(new(row.GetString(2), row.GetString(3))), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
                .Comment = row.IsDBNull(4) ? null : row.GetString(4)),
    ];

    /// <summary>The id of a composite type.</summary>
    public static ElementId IdOf(QualifiedName name) => new(KindId, name);

    /// <summary>PostgreSQL keeps it with the tables, and <c>COMMENT ON COLUMN</c> finds its attributes there.</summary>
    public IEnumerable<TakenName> GetOtherNames(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return [new(TableKind.RelationScope, element.Id.Name) { IsOwnName = true }];
    }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var create = (CompositeTypeStmt)statement.Statement;
        var type = context.Define(IdOf(context.QualifyNew(create.Typevar.Schemaname, create.Typevar.Relname)), statement.GetNameSpanAfter("TYPE"));
        var position = 0;
        foreach (var definition in create.Coldeflist.Select(node => node.ColumnDef))
        {
            var id = AttributeKind.IdOf(type.Id.Name, definition.Colname);
            var span = statement.GetTokenSpan(definition.Location) ?? statement.Span;
            if (type.HasChild(id))
            {
                context.Diagnostics.Add(new(RepeatedAttribute, context.Locate(span), TypeMessages.PGDT1041(type.Id, definition.Colname)));
                continue;
            }

            context.DefineChild(type, id, span)
                .Set(AttributeKind.Position, ++position)
                .Set(AttributeKind.Type, PostgresSqlParser.Instance.Deparse(definition.TypeName))
                .Set(AttributeKind.Collation, definition.CollClause is { } collate ? new QualifiedName([.. collate.Collname.Select(part => part.String.Sval)]).ToString() : null);
        }
    }

    /// <summary>PostgreSQL refuses to change the type of an attribute that has values.</summary>
    public bool MustReplace(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        return difference.Children.Any(child => child.Kind == DifferenceKind.Alter && (child.Find(AttributeKind.Type) is not null || child.Find(AttributeKind.Collation) is not null))
            && !TypeNames.FindColumns(difference.Target!, context).IsEmpty;
    }

    /// <inheritdoc />
    public ReplacedElement? SetAside(Difference difference, PlanningContext context) => TypeNames.SetAside(difference, "TYPE", context);

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        var id = difference.Id;
        switch (difference.Kind)
        {
            case DifferenceKind.Drop:
                return [new(id, OperationKind.Drop, $"DROP TYPE {difference.Target!.Id.Name.ToSql()}", TypeMessages.PlanDropType(id))];
            case DifferenceKind.Create:
                var attributes = AttributeKind.Of(difference.Source!).Select(attribute => $"\n    {AttributeKind.Definition(attribute)}");
                return TypeOperations.RenameAndComment(difference, "TYPE").Prepend(
                    new(id, OperationKind.Create, $"CREATE TYPE {id.Name.ToSql()} AS ({string.Join(',', attributes)}\n)", TypeMessages.PlanCreateType(id)));
            default:
                return TypeOperations.RenameAndComment(difference, "TYPE");
        }
    }
}
