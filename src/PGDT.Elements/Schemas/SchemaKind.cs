using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Schemas;

/// <summary>Schemas.</summary>
/// <remarks>
/// <c>public</c> is a schema like any other: a project that does not define it leaves it alone. References to it are
/// valid in both cases, because a new database has it.
/// </remarks>
public sealed class SchemaKind : IElementKind, IStatementBinder, IElementValidator, ICatalogReader
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "schema";

    private const string ReservedPrefix = "pg_";

    // public has it in every database, so saying it says nothing. schemas.sql leaves it out too.
    private const string DefaultPublicComment = "standard public schema";
    private const string InformationSchema = "information_schema";

    /// <summary>PGDT1017: objects inside <c>CREATE SCHEMA</c>.</summary>
    public static readonly DiagnosticDescriptor NestedObjects = new("PGDT1017", DiagnosticSeverity.Error);

    /// <summary>PGDT2007: a name that PostgreSQL keeps for itself.</summary>
    public static readonly DiagnosticDescriptor ReservedName = new("PGDT2007", DiagnosticSeverity.Error);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => SchemaMessages.SchemaDisplayName();

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [];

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
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        if (statement.Statement is CommentStmt comment)
        {
            var schema = comment.Object.String.Sval;
            context.Supplement(new(KindId, new(schema)), statement.GetNameSpanAfter("SCHEMA"))
                .Comment = schema == "public" && comment.Comment == DefaultPublicComment ? null : comment.Comment;
            return;
        }

        var create = (CreateSchemaStmt)statement.Statement;
        if (create.SchemaElts.Count > 0)
        {
            context.Diagnostics.Add(new(NestedObjects, context.Locate(statement.Span), SchemaMessages.PGDT1017()));
        }

        var owner = create.Authrole is null ? null : OwnerFacet.NameOf(create.Authrole, statement, context);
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
