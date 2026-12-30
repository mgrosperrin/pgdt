using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Indexes;
using PGDT.Elements.Queries;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Views;

/// <summary>A view. Its columns are children, which the query decides.</summary>
public sealed class ViewKind : IStatementBinder, ITemplateExpander, IReferenceResolver, ICatalogReader, IPropertyComparer, IElementPlanner, IElementRenamer, INameRewriter
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "view";

    /// <summary>The value of <see cref="CheckOption"/> for the conditions of this view only.</summary>
    public const string LocalCheck = "local";

    /// <summary>The value of <see cref="CheckOption"/> for this view and those under it.</summary>
    public const string CascadedCheck = "cascaded";

    /// <summary>Whether a row that is written through the view must be in it: <see cref="LocalCheck"/>, <see cref="CascadedCheck"/> or nothing.</summary>
    public static readonly ElementProperty<string?> CheckOption = ElementProperty.Text("checkOption", ViewMessages.ViewPropertyCheckOption());

    /// <summary>Whether the conditions of the view come before those of the queries that use it.</summary>
    public static readonly ElementProperty<bool> IsSecurityBarrier = ElementProperty.Flag("isSecurityBarrier", ViewMessages.ViewPropertySecurityBarrier());

    /// <summary>Whether the rights are those of who reads the view, and not of its owner.</summary>
    public static readonly ElementProperty<bool> IsSecurityInvoker = ElementProperty.Flag("isSecurityInvoker", ViewMessages.ViewPropertySecurityInvoker());

    /// <summary>PGDT1045: an option that views do not have, or a value that it cannot have.</summary>
    public static readonly DiagnosticDescriptor UnknownOption = new("PGDT1045", DiagnosticSeverity.Error);

    private const string Barrier = "security_barrier", Invoker = "security_invoker", Check = "check_option";

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => ViewMessages.ViewDisplayName();

    /// <inheritdoc />
    public string NameScope => TableKind.RelationScope;

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties =>
        [ViewDefinition.Query, ViewDefinition.ColumnNames, ViewDefinition.HasUnknownColumns, ScriptPlaces.Property, CheckOption, IsSecurityBarrier, IsSecurityInvoker];

    /// <inheritdoc />
    public string DocumentationPage => "objects/views.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<ViewStmt>(), StatementShape.Of<CommentStmt>(ObjectType.ObjectView)];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(ViewKind), "views.sql", (row, context) =>
        {
            var view = context.Define(IdOf(new(row.GetString(2), row.GetString(3))), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
                .Set(ViewDefinition.Query, row.GetString(4).Trim().TrimEnd(';'));
            view.Comment = row.IsDBNull(5) ? null : row.GetString(5);
            foreach (var option in row.GetFieldValue<string[]>(6).Select(option => option.Split('=', 2)))
            {
                SetOption(view, option[0], option.ElementAtOrDefault(1) ?? "true");
            }
        }),
    ];

    /// <summary>A view is also the type of its rows.</summary>
    public IEnumerable<TakenName> GetOtherNames(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return [new(TypeNames.Scope, element.Id.Name) { IsReference = true }];
    }

    /// <summary>The id of a view.</summary>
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

        var create = (ViewStmt)statement.Statement;
        UnsupportedClause.CheckPersistence(create.View, statement, context);
        var view = context.Define(
            IdOf(context.QualifyNew(create.View.Schemaname, create.View.Relname)), statement.GetNameSpan(create.View.Location) ?? statement.Span);
        ViewDefinition.Bind(view, create.Query.SelectStmt, create.Aliases, statement, context);
        foreach (var (name, option) in StatementOptions.Read(create.Options, statement, context).OrderBy(option => option.Key, StringComparer.Ordinal))
        {
            var value = StorageParameters.ValueOf(option);
            if (option.Defnamespace.Length > 0 || !SetOption(view, name, value))
            {
                context.Diagnostics.Add(new(UnknownOption, view.Origin, ViewMessages.PGDT1045(option.Defnamespace.Length > 0 ? $"{option.Defnamespace}.{name}" : name, value)));
            }
        }

        if (create.WithCheckOption is ViewCheckOption.LocalCheckOption or ViewCheckOption.CascadedCheckOption)
        {
            if (view.Get(CheckOption) is not null)
            {
                context.Diagnostics.Add(new(StatementOptions.RepeatedOption, view.Origin, ElementMessages.PGDT1019("CHECK OPTION")));
            }

            view.Set(CheckOption, create.WithCheckOption == ViewCheckOption.LocalCheckOption ? LocalCheck : CascadedCheck);
        }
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
        ViewDefinition.Compare(definition, source, target, context);

    /// <summary>The same query again changes nothing.</summary>
    public bool CanSetAgain(ElementProperty definition) => ReferenceEquals(definition, ViewDefinition.Query);

    /// <inheritdoc />
    public bool MustReplace(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        return ViewDefinition.HasOtherColumns(difference.Source!, difference.Target!, difference.Find(ViewDefinition.Query) is not null);
    }

    /// <inheritdoc />
    public bool CanMove(Element element) => true;

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER VIEW {element.Id.Name.ToSql()} RENAME TO {SqlIdentifier.Quote(newId.Name.Name)}", ViewMessages.PlanRenameView(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Move(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER VIEW {element.Id.Name.ToSql()} SET SCHEMA {SqlIdentifier.Quote(newId.Name.Parts[0])}", ViewMessages.PlanMoveView(element.Id, newId))];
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
            yield return new(id, OperationKind.Drop, $"DROP VIEW {difference.Target!.Id.Name.ToSql()}", ViewMessages.PlanDropView(id));
            yield break;
        }

        var view = difference.Source!;
        if (difference.Kind == DifferenceKind.Create)
        {
            yield return new(id, OperationKind.Create, $"CREATE VIEW {Definition(view)}", ViewMessages.PlanCreateView(id));
        }
        else if (difference.Find(ViewDefinition.Query) is not null || difference.Children.Any(child => child.Kind == DifferenceKind.Create))
        {
            // It gives the view its options too.
            yield return new(id, OperationKind.Replace, $"CREATE OR REPLACE VIEW {Definition(view)}", ViewMessages.PlanReplaceView(id));
        }
        else
        {
            var set = new List<string>();
            var reset = new List<string>();
            foreach (var (property, name) in new (ElementProperty, string)[] { (CheckOption, Check), (IsSecurityBarrier, Barrier), (IsSecurityInvoker, Invoker) })
            {
                if (difference.Find(property) is not null)
                {
                    var option = OptionsOf(view).FirstOrDefault(option => option.Name == name);
                    (option.Name is null ? reset : set).Add(option.Name is null ? name : $"{name} = {option.Value}");
                }
            }

            if (set.Count > 0)
            {
                yield return new(id, OperationKind.Alter, $"ALTER VIEW {id.Name.ToSql()} SET ({string.Join(", ", set)})", ViewMessages.PlanAlterView(id));
            }

            if (reset.Count > 0)
            {
                yield return new(id, OperationKind.Alter, $"ALTER VIEW {id.Name.ToSql()} RESET ({string.Join(", ", reset)})", ViewMessages.PlanAlterView(id));
            }
        }

        if (difference.Kind == DifferenceKind.Create ? view.Comment is not null : difference.Find(ElementProperty.Comment) is not null)
        {
            yield return new(id, OperationKind.Alter, $"COMMENT ON VIEW {id.Name.ToSql()} IS {SqlLiteral.Quote(view.Comment)}", ViewMessages.PlanCommentView(id));
        }
    }

    private static string Definition(Element view)
    {
        string[] options = [.. OptionsOf(view).Select(option => $"{option.Name} = {option.Value}")];
        return $"{ViewDefinition.NameToSql(view)}{(options.Length == 0 ? "" : $" WITH ({string.Join(", ", options)})")} AS\n{view.Get(ViewDefinition.Query)}";
    }

    private static IEnumerable<(string Name, string Value)> OptionsOf(Element view)
    {
        if (view.Get(CheckOption) is { } check)
        {
            yield return (Check, check);
        }

        if (view.Get(IsSecurityBarrier))
        {
            yield return (Barrier, "true");
        }

        if (view.Get(IsSecurityInvoker))
        {
            yield return (Invoker, "true");
        }
    }

    /// <returns>Whether PostgreSQL accepts it.</returns>
    private static bool SetOption(ElementBuilder view, string name, string value)
    {
        var flag = StorageParameters.ReadFlag(value);
        switch (name)
        {
            case Barrier when flag is not null:
                view.Set(IsSecurityBarrier, flag.Value);
                return true;
            case Invoker when flag is not null:
                view.Set(IsSecurityInvoker, flag.Value);
                return true;
            case Check when value.ToLowerInvariant() is LocalCheck or CascadedCheck:
                view.Set(CheckOption, value.ToLowerInvariant());
                return true;
            default:
                return false;
        }
    }
}
