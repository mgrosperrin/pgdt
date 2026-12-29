using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Security;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Schemas;

/// <summary>Schemas.</summary>
/// <remarks>
/// <c>public</c> is a schema like any other: a project that does not define it leaves it alone. References to it are
/// valid in both cases, because a new database has it.
/// </remarks>
public sealed class SchemaKind : IElementKind, IStatementBinder, IElementValidator, ICatalogReader, IPropertyComparer, IElementPlanner, IElementRenamer
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "schema";

    private const string ReservedPrefix = "pg_";

    // schemas.sql has it too.
    private const string DefaultPublicComment = "standard public schema";
    private const string InformationSchema = "information_schema";

    /// <summary>
    /// Whether a script or a person chose the comment, even to have none. PostgreSQL gives one to <c>public</c> and to
    /// extensions, which a project does not have to say.
    /// </summary>
    public static readonly ElementProperty<bool> HasOwnComment =
        ElementProperty.Flag("hasOwnComment", SchemaMessages.SchemaPropertyHasOwnComment(), PropertyComparison.NotCompared);

    /// <summary>PGDT1017: objects inside <c>CREATE SCHEMA</c>.</summary>
    public static readonly DiagnosticDescriptor NestedObjects = new("PGDT1017", DiagnosticSeverity.Error);

    /// <summary>PGDT2007: a name that PostgreSQL keeps for itself.</summary>
    public static readonly DiagnosticDescriptor ReservedName = new("PGDT2007", DiagnosticSeverity.Error);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => SchemaMessages.SchemaDisplayName();

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [HasOwnComment];

    /// <inheritdoc />
    public string DocumentationPage => "objects/schemas-extensions.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements =>
        [StatementShape.Of<CreateSchemaStmt>(), StatementShape.Of<CommentStmt>(ObjectType.ObjectSchema)];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(SchemaKind), "schemas.sql", (row, context) =>
            context.Define(IdOf(row.GetString(2)), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
                .Set(HasOwnComment, row.GetBoolean(4))
                .Comment = row.IsDBNull(3) ? null : row.GetString(3)),
    ];

    /// <summary>The id of a schema.</summary>
    public static ElementId IdOf(string name) => new(KindId, new(name));

    /// <summary>
    /// Whether PostgreSQL keeps a schema for itself: it refuses to create it. It lets a superuser add objects to
    /// <c>information_schema</c>, but PGDT does not read the objects of these schemas, so a project cannot have any.
    /// </summary>
    internal static bool IsReserved(string name) => name.StartsWith(ReservedPrefix, StringComparison.Ordinal) || name == InformationSchema;

    /// <inheritdoc />
    public string? SchemaOf(ElementId id) => id.Name.Name;

    /// <inheritdoc />
    public bool IsInNewDatabase(ElementId id) => id.Name.Name == "public";

    /// <inheritdoc />
    public bool IsAsCreated(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return !element.Get(HasOwnComment);
    }

    /// <inheritdoc />
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context) =>
        CompareComment(definition, source, target);

    /// <summary>Two comments that nobody chose are the same, although only a database knows what they say.</summary>
    internal static ComparisonResult? CompareComment(ElementProperty definition, Element source, Element target) =>
        ReferenceEquals(definition, ElementProperty.Comment) && !source.Get(HasOwnComment) && !target.Get(HasOwnComment) ? ComparisonResult.Equal : null;

    /// <inheritdoc />
    public bool IsNamespace => true;

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER SCHEMA {element.Id.Name.ToSql()} RENAME TO {SqlIdentifier.Quote(newId.Name.Name)}", SchemaMessages.PlanRenameSchema(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        var name = SqlIdentifier.Quote(difference.Id.Name.Name);
        if (difference.Kind == DifferenceKind.Drop)
        {
            yield return new(difference.Id, OperationKind.Drop, $"DROP SCHEMA {name}", SchemaMessages.PlanDropSchema(difference.Id));
            yield break;
        }

        var schema = difference.Source!;
        if (difference.Kind == DifferenceKind.Create)
        {
            var owner = schema.Get(OwnerFacet.Owner);
            yield return new(difference.Id, OperationKind.Create, $"CREATE SCHEMA {name}{(owner is null ? "" : $" AUTHORIZATION {SqlIdentifier.Quote(owner)}")}", SchemaMessages.PlanCreateSchema(difference.Id))
            {
                Roles = owner is null ? [] : [owner],
            };
        }

        var isDefault = difference.Id.Name.Name == "public" && !schema.Get(HasOwnComment);
        if (difference.Find(ElementProperty.Comment) is not null || (difference.Kind == DifferenceKind.Create && (schema.Comment is not null || isDefault)))
        {
            var comment = schema.Comment ?? (isDefault ? DefaultPublicComment : null);
            yield return new(difference.Id, OperationKind.Alter, $"COMMENT ON SCHEMA {name} IS {SqlLiteral.Quote(comment)}", SchemaMessages.PlanCommentSchema(difference.Id));
        }
    }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        if (statement.Statement is CommentStmt comment)
        {
            context.Supplement(new(KindId, new(comment.Object.String.Sval)), statement.GetNameSpanAfter("SCHEMA")).Set(HasOwnComment, true).Comment = comment.Comment;
            return;
        }

        var create = (CreateSchemaStmt)statement.Statement;
        if (create.SchemaElts.Count > 0)
        {
            context.Diagnostics.Add(new(NestedObjects, context.Locate(statement.Span), SchemaMessages.PGDT1017()));
        }

        var owner = create.Authrole is null ? null : RoleNames.Read(create.Authrole, acceptsPublic: false, statement, context);
        var name = create.Schemaname.Length > 0 ? create.Schemaname : owner;
        if (name is not null)
        {
            var word = create.Schemaname.Length > 0 ? "SCHEMA" : "AUTHORIZATION";
            context.Define(IdOf(name), statement.GetNameSpanAfter(word)).Set(OwnerFacet.Owner, owner);
        }
    }

    /// <inheritdoc />
    public void Validate(Element element, ValidationContext context)
    {
        if (IsReserved(element.Id.Name.Name))
        {
            context.Diagnostics.Add(new(ReservedName, element.Origin, SchemaMessages.PGDT2007(element.Id)));
        }
    }
}
