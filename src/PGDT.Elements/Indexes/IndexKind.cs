using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Elements.Expressions;
using PGDT.Elements.Tables;
using PGDT.Elements.Views;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Elements.Indexes;

/// <summary>An index of a table or of a materialized view. The one of a primary key, or of another constraint, is a part of the constraint.</summary>
/// <remarks>It is a child of its table, which decides its schema: <c>app.t.i</c> is the index <c>app.i</c> of <c>app.t</c>.</remarks>
public sealed class IndexKind : IStatementBinder, INameGenerator, IReferenceResolver, ICatalogReader, IPropertyComparer, IElementPlanner, IElementRenamer, INameRewriter
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "index";

    /// <summary>Whether two rows cannot have the same keys.</summary>
    public static readonly ElementProperty<bool> IsUnique = ElementProperty.Flag("isUnique", IndexMessages.IndexPropertyUnique());

    /// <summary>Whether a unique index accepts NULL only once.</summary>
    public static readonly ElementProperty<bool> IsNullsNotDistinct = ElementProperty.Flag("isNullsNotDistinct", IndexMessages.IndexPropertyNullsNotDistinct());

    /// <summary>Whether PostgreSQL does not use it, because it never finished to build it. Only a database says it.</summary>
    public static readonly ElementProperty<bool> IsInvalid = ElementProperty.Flag("isInvalid", IndexMessages.IndexPropertyInvalid());

    /// <summary>Whether the script says <c>ON ONLY</c>, until the table is known. It only means something for a partitioned one.</summary>
    private static readonly ElementProperty<bool> IsOnly = ElementProperty.Flag("isOnly", IndexMessages.IndexPropertyInvalid(), PropertyComparison.NotCompared);

    /// <summary>Builds the indexes of tables that exist without stopping those who write in them.</summary>
    public static readonly OptionDefinition<bool> CreateConcurrently =
        OptionDefinition.Flag("createIndexesConcurrently", OptionScope.Deployment, IndexMessages.OptionCreateIndexesConcurrently());

    /// <summary>PGDT0019: an index that PostgreSQL does not use.</summary>
    public static readonly DiagnosticDescriptor Invalid = new("PGDT0019", DiagnosticSeverity.Warning);

    /// <summary>PGDT1036: an index that PostgreSQL names.</summary>
    public static readonly DiagnosticDescriptor Unnamed = new("PGDT1036", DiagnosticSeverity.Info);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => IndexMessages.IndexDisplayName();

    /// <inheritdoc />
    public ImmutableArray<string> ParentKinds => [TableKind.KindId, MaterializedViewKind.KindId];

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties =>
    [
        ScriptPlaces.Property, IndexDefinition.Method, IndexDefinition.Keys, IndexDefinition.Included, IndexDefinition.Predicate, IndexDefinition.Storage, IndexDefinition.Tablespace, IndexDefinition.IsReplicaIdentity,
        IsUnique, IsNullsNotDistinct, IsInvalid, IsOnly,
    ];

    /// <inheritdoc />
    public string DocumentationPage => "objects/indexes.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<IndexStmt>(), StatementShape.Of<CommentStmt>(ObjectType.ObjectIndex)];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } = [CatalogQuery.FromFile(typeof(IndexKind), "indexes.sql", (row, context) =>
    {
        if (context.Find(new(row.GetFieldValue<uint>(2), row.GetFieldValue<uint>(3))) is not { } table
            || PostgresSqlParser.Instance.ParseScript(SourceText.From(row.GetString(5))).Statements is not [{ Statement: IndexStmt definition }])
        {
            return;
        }

        var index = context.DefineChild(table, IdOf(table.Id.Name, row.GetString(4)), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)));
        Read(index, table.Id.Name, definition);

        // The server only writes a schema that the name needs.
        index.Set(IndexDefinition.Keys, [.. IndexKey.Read(index.Get(IndexDefinition.Keys)).Select(key => IndexResolver.WithSchemas(key).ToValue())])
            .Set(IndexDefinition.Tablespace, row.IsDBNull(6) ? null : row.GetString(6))
            .Set(IsInvalid, !row.GetBoolean(8))
            .Set(IndexDefinition.IsReplicaIdentity, row.GetBoolean(9));
        index.Comment = row.IsDBNull(7) ? null : row.GetString(7);
        if (index.Get(IsInvalid))
        {
            context.Diagnostics.Add(new(Invalid, null, IndexMessages.PGDT0019(index.Id)));
        }
    })];

    /// <summary>The id of an index.</summary>
    public static ElementId IdOf(QualifiedName table, string name)
    {
        ArgumentNullException.ThrowIfNull(table);
        return new(KindId, table.Append(name));
    }

    /// <summary>Its name is one of the tables of the schema, where statements such as <c>COMMENT ON INDEX</c> look for it.</summary>
    public IEnumerable<TakenName> GetOtherNames(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return [new(TableKind.RelationScope, NameInSchema(element.Id)) { IsOwnName = true }];
    }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        if (statement.Statement is CommentStmt comment)
        {
            context.Supplement(new(TableKind.RelationScope, new([.. comment.Object.List.Items.Select(item => item.String.Sval)])) { Kind = KindId }, statement.GetNameSpanAfter("INDEX"))
                .Comment = comment.Comment;
            return;
        }

        var create = (IndexStmt)statement.Statement;
        var table = create.Relation.Schemaname.Length == 0 ? new QualifiedName(create.Relation.Relname) : new(create.Relation.Schemaname, create.Relation.Relname);
        var tableSpan = statement.GetNameSpan(create.Relation.Location) ?? statement.Span;
        var isUnnamed = create.Idxname.Length == 0;

        // Nobody writes the first character. The names of a table that is a copy come before.
        var index = context.DefineChild(
            new ElementTarget(TableKind.RelationScope, table), KindId, isUnnamed ? "\u0001on" : create.Idxname,
            isUnnamed ? tableSpan : statement.GetNameSpanAfter(create.Concurrent ? "CONCURRENTLY" : "INDEX"));
        index.IsNameGenerated = isUnnamed;
        Read(index, table, create);
        IndexKey.RecordPlaces(index, create.IndexParams.Select(node => node.IndexElem), create.WhereClause, statement);
        index.Set(IsOnly, !create.Relation.Inh);
        IndexDefinition.Check(
            index.Get(IndexDefinition.Method)!, [.. create.IndexParams.Select(node => node.IndexElem)], create.IndexIncludingParams, create.Options, create.Unique, isExclusion: false,
            index, statement, context);
        if (isUnnamed)
        {
            context.Diagnostics.Add(new(Unnamed, index.Origin, IndexMessages.PGDT1036(table)));
        }
    }

    /// <summary>The name of PostgreSQL: <c>t_a_lower_idx</c>.</summary>
    public QualifiedName GenerateName(Element element, Element? parent, NamingContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(context);
        var (table, schema) = (parent.Id.Name, parent.Id.Name.Qualifier!);
        return table.Append(GeneratedName.Find(table.Name, IndexColumnNames.Join(element), "idx", candidate => context.IsUsed(TableKind.RelationScope, schema.Append(candidate))));
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        if (element.Get(IsOnly) && context.Parent?.Get(TableKind.PartitionStrategy) is not null)
        {
            // PostgreSQL would not build it for the partitions, and never use it.
            context.Diagnostics.Add(new(UnsupportedClause.Unsupported, element.Origin, ElementMessages.PGDT1021("ON ONLY")));
        }

        element.Set(IsOnly, false);
        new IndexResolver(element, context).Resolve();
    }

    /// <summary>PostgreSQL adds casts to expressions, and leaves out what is usual.</summary>
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context) =>
        IndexComparison.Compare(definition, source, target, context);

    /// <inheritdoc />
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(before);
        IndexDefinition.RewriteNames(element, before.Id.Name.Qualifier!, names);
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER INDEX {NameInSchema(element.Id).ToSql()} RENAME TO {SqlIdentifier.Quote(newId.Name.Name)}", IndexMessages.PlanRenameIndex(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        return new IndexPlan(difference, context).Operations();
    }

    /// <summary>The name that statements use: an index is in the schema of its table.</summary>
    internal static QualifiedName NameInSchema(ElementId index) => index.Name.Qualifier!.Qualifier!.Append(index.Name.Name);

    private static void Read(ElementBuilder index, QualifiedName table, IndexStmt create)
    {
        // An old name that PostgreSQL still accepts.
        var method = create.AccessMethod switch { "" => IndexMethod.Default, "rtree" => "gist", var name => name };
        index.Set(IndexDefinition.Method, method)
            .Set(IndexDefinition.Keys, [.. create.IndexParams.Select(node => IndexKey.Bind(table, node.IndexElem).ToValue())])
            .Set(IndexDefinition.Included, IndexDefinition.IncludedOf(table, create.IndexIncludingParams))
            .Set(IndexDefinition.Predicate, create.WhereClause?.Unwrap() is { } where ? PostgresSqlParser.Instance.Deparse(where) : null)
            .Set(IndexDefinition.Tablespace, create.TableSpace.Length == 0 ? null : create.TableSpace)
            .Set(IsUnique, create.Unique)
            .Set(IsNullsNotDistinct, create.NullsNotDistinct);
        IndexDefinition.SetStorage(index, method, create.Options);
    }
}
