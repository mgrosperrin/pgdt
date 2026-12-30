using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Elements.Expressions;
using PGDT.Elements.Indexes;
using PGDT.Elements.Queries;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Views;

/// <summary>A materialized view: a query and its result, which PostgreSQL stores. It can have indexes.</summary>
public sealed class MaterializedViewKind : IStatementBinder, ITemplateExpander, IReferenceResolver, ICatalogReader, IPropertyComparer, IElementPlanner, IElementRenamer, INameRewriter
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "materialized-view";

    /// <summary>The way to store the rows, when it is not the usual one.</summary>
    public static readonly ElementProperty<string?> AccessMethod = ElementProperty.Text("accessMethod", ViewMessages.MaterializedPropertyAccessMethod());

    /// <summary>Whether it is created without its rows. It says nothing about the structure, so nobody compares it.</summary>
    public static readonly ElementProperty<bool> HasNoData = ElementProperty.Flag("hasNoData", ViewMessages.MaterializedPropertyNoData(), PropertyComparison.NotCompared);

    /// <summary>Fills the materialized views that a deployment creates.</summary>
    public static readonly OptionDefinition<bool> Populate =
        OptionDefinition.Flag("populateMaterializedViews", OptionScope.Deployment, ViewMessages.OptionPopulateMaterializedViews(), defaultValue: true);

    // The name of the usual way, for StorageParameters too.
    private const string Heap = "heap";

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => ViewMessages.MaterializedDisplayName();

    /// <inheritdoc />
    public string NameScope => TableKind.RelationScope;

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties =>
        [ViewDefinition.Query, ViewDefinition.ColumnNames, ViewDefinition.HasUnknownColumns, ScriptPlaces.Property, AccessMethod, IndexDefinition.Storage, IndexDefinition.Tablespace, HasNoData];

    /// <inheritdoc />
    public string DocumentationPage => "objects/views.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<CreateTableAsStmt>(ObjectType.ObjectMatview), StatementShape.Of<CommentStmt>(ObjectType.ObjectMatview)];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(MaterializedViewKind), "materialized-views.sql", (row, context) =>
        {
            var view = context.Define(IdOf(new(row.GetString(2), row.GetString(3))), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
                .Set(ViewDefinition.Query, row.GetString(4).Trim().TrimEnd(';'))
                .Set(AccessMethod, row.IsDBNull(7) ? null : row.GetString(7))
                .Set(IndexDefinition.Tablespace, row.IsDBNull(8) ? null : row.GetString(8))
                .Set(HasNoData, !row.GetBoolean(9));
            view.Comment = row.IsDBNull(5) ? null : row.GetString(5);
            var storage = StorageParameters.None.SetItems(row.GetFieldValue<string[]>(6).Select(option => option.Split('=', 2)).Select(option => KeyValuePair.Create(option[0], option.ElementAtOrDefault(1) ?? "true")));
            view.Set(IndexDefinition.Storage, StorageParameters.ToValue(StorageParameters.Normalize(Heap, storage)).Entries);
        }),
    ];

    /// <summary>It is also the type of its rows.</summary>
    public IEnumerable<TakenName> GetOtherNames(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return [new(TypeNames.Scope, element.Id.Name) { IsReference = true }];
    }

    /// <summary>The id of a materialized view.</summary>
    public static ElementId IdOf(QualifiedName name) => new(KindId, name);

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        if (statement.Statement is CommentStmt comment)
        {
            context.Supplement(new(NameScope, new([.. comment.Object.List.Items.Select(item => item.String.Sval)])) { Kind = KindId }, statement.GetNameSpanAfter("VIEW"))
                .Comment = comment.Comment;
            return;
        }

        var create = (CreateTableAsStmt)statement.Statement;
        var into = create.Into;
        UnsupportedClause.CheckPersistence(into.Rel, statement, context);
        var view = context.Define(
            IdOf(context.QualifyNew(into.Rel.Schemaname, into.Rel.Relname)), statement.GetNameSpan(into.Rel.Location) ?? statement.Span);
        if (create.Query.SelectStmt is not { } query)
        {
            // EXECUTE
            UnsupportedClause.Report("EXECUTE", -1, statement, context);
            return;
        }

        ViewDefinition.Bind(view, query, into.ColNames, statement, context);
        var method = into.AccessMethod.Length == 0 ? Heap : into.AccessMethod;
        view.Set(AccessMethod, method == Heap ? null : method)
            .Set(IndexDefinition.Tablespace, into.TableSpaceName.Length == 0 ? null : into.TableSpaceName)
            .Set(HasNoData, into.SkipData);
        IndexDefinition.SetStorage(view, method, into.Options);
        IndexDefinition.CheckStorage(method, into.Options, view, statement, context);
    }

    /// <inheritdoc />
    public bool MustExpand(Element element) => true;

    /// <inheritdoc />
    public ImmutableArray<ElementTarget> GetTemplates(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return ViewDefinition.GetTemplates(element);
    }

    /// <inheritdoc />
    public void Expand(ElementBuilder element, ExpansionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        ViewDefinition.Expand(element, context);
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        ViewDefinition.Resolve(element, context);
    }

    /// <inheritdoc />
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context) =>
        ReferenceEquals(definition, IndexDefinition.Tablespace) ? IndexComparison.Compare(definition, source, target, context) : ViewDefinition.Compare(definition, source, target, context);

    /// <summary>PostgreSQL cannot give it another query. A query that may be the same stays: computing it again can be long.</summary>
    public bool MustReplace(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        var (source, target) = (difference.Source!, difference.Target!);
        var query = difference.Find(ViewDefinition.Query);
        return query is { IsUnverifiable: false } || ViewDefinition.HasOtherColumns(source, target, query is not null) || ViewDefinition.HasOtherColumns(target, source, hasOtherQuery: false);
    }

    /// <inheritdoc />
    public bool CanMove(Element element) => true;

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER MATERIALIZED VIEW {element.Id.Name.ToSql()} RENAME TO {SqlIdentifier.Quote(newId.Name.Name)}", ViewMessages.PlanRenameView(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Move(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER MATERIALIZED VIEW {element.Id.Name.ToSql()} SET SCHEMA {SqlIdentifier.Quote(newId.Name.Parts[0])}", ViewMessages.PlanMoveView(element.Id, newId))];
    }

    /// <inheritdoc />
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.Set(ViewDefinition.Query, QueryNames.Rewrite(element.Get(ViewDefinition.Query), names));
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        var id = difference.Id;
        if (difference.Kind == DifferenceKind.Drop)
        {
            yield return new(id, OperationKind.Drop, $"DROP MATERIALIZED VIEW {difference.Target!.Id.Name.ToSql()}", ViewMessages.PlanDropView(id));
            yield break;
        }

        var view = difference.Source!;
        if (difference.Kind == DifferenceKind.Create)
        {
            var isFilled = context.Options.Get(Populate) && !view.Get(HasNoData);
            yield return new(id, OperationKind.Create, $"CREATE MATERIALIZED VIEW {Definition(view, isFilled)}", isFilled ? ViewMessages.PlanCreateFilledView(id) : ViewMessages.PlanCreateEmptyView(id));
        }
        else
        {
            var name = $"ALTER MATERIALIZED VIEW {id.Name.ToSql()}";
            if (difference.Find(AccessMethod) is not null)
            {
                yield return new(id, OperationKind.Alter, $"{name} SET ACCESS METHOD {SqlIdentifier.Quote(view.Get(AccessMethod) ?? Heap)}", ViewMessages.PlanStoreView(id)) { RequiresExclusiveLock = true };
            }

            foreach (var operation in IndexPlan.AlterOptions(difference, name, ViewMessages.PlanAlterView(id), tablespace => IndexMessages.PlanMoveIndex(id, tablespace)))
            {
                yield return operation;
            }
        }

        if (difference.Kind == DifferenceKind.Create ? view.Comment is not null : difference.Find(ElementProperty.Comment) is not null)
        {
            yield return new(id, OperationKind.Alter, $"COMMENT ON MATERIALIZED VIEW {id.Name.ToSql()} IS {SqlLiteral.Quote(view.Comment)}", ViewMessages.PlanCommentView(id));
        }
    }

    private static string Definition(Element view, bool isFilled) => string.Concat(
        ViewDefinition.NameToSql(view),
        view.Get(AccessMethod) is { } method ? $" USING {SqlIdentifier.Quote(method)}" : "",
        IndexDefinition.OptionsToSql(view, "TABLESPACE"),
        $" AS\n{view.Get(ViewDefinition.Query)}",
        isFilled ? "" : "\nWITH NO DATA");
}
