using System.Collections.Immutable;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Elements.Expressions;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Types;

/// <summary>A condition on the values of a domain.</summary>
/// <remarks><c>NOT NULL</c> is a property of the domain, although PostgreSQL 17 makes it a constraint.</remarks>
public sealed class DomainConstraintKind : IElementKind, IStatementBinder, INameGenerator, IReferenceResolver, ICatalogReader, IPropertyComparer, IElementPlanner, IElementRenamer, INameRewriter
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "domain-constraint";

    /// <summary>The condition, on <c>VALUE</c>.</summary>
    public static readonly ElementProperty<string?> Expression = ElementProperty.Sql("expression", TypeMessages.DomainConstraintPropertyExpression());

    /// <summary>Whether the values that were there before it can break it. Only a database says it.</summary>
    public static readonly ElementProperty<bool> IsNotValidated = ElementProperty.Flag("isNotValidated", TypeMessages.DomainConstraintPropertyNotValidated());

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => TypeMessages.DomainConstraintDisplayName();

    /// <inheritdoc />
    public ImmutableArray<string> ParentKinds => [DomainKind.KindId];

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Expression, IsNotValidated, ScriptPlaces.Property];

    /// <inheritdoc />
    public string DocumentationPage => TypeNames.DocumentationPage;

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<CommentStmt>(ObjectType.ObjectDomconstraint)];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } = [CatalogQuery.FromFile(typeof(DomainConstraintKind), "domain-constraints.sql", (row, context) =>
    {
        if (context.Find(new(row.GetFieldValue<uint>(2), row.GetFieldValue<uint>(3))) is { } domain)
        {
            context.DefineChild(domain, IdOf(domain.Id.Name, row.GetString(4)), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
                .Set(Expression, row.GetString(5))
                .Set(IsNotValidated, !row.GetBoolean(6))
                .Comment = row.IsDBNull(7) ? null : row.GetString(7);
        }
    })];

    /// <summary>The id of a constraint of a domain.</summary>
    public static ElementId IdOf(QualifiedName domain, string name)
    {
        ArgumentNullException.ThrowIfNull(domain);
        return new(KindId, domain.Append(name));
    }

    /// <summary>PostgreSQL looks at the constraints of the tables too when it needs a new name.</summary>
    public IEnumerable<TakenName> GetOtherNames(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return [new(ConstraintKind.SchemaScope, element.Id.Name.Qualifier!.Qualifier!.Append(element.Id.Name.Name), IsExclusive: false)];
    }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var comment = (CommentStmt)statement.Statement;
        var parts = comment.Object.List.Items;
        context.Supplement(new(KindId, new(parts[^1].String.Sval), Parent: TypeNames.TargetOf(parts[0].TypeName) with { Kind = DomainKind.KindId }), statement.GetNameSpanAfter("CONSTRAINT"))
            .Comment = comment.Comment;
    }

    /// <summary>The names of PostgreSQL: <c>d_check</c>, <c>d_check1</c>.</summary>
    public QualifiedName GenerateName(Element element, Element? parent, NamingContext context)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(context);
        var domain = parent.Id.Name;
        return domain.Append(GeneratedName.Find(domain.Name, null, "check", candidate => context.IsUsed(ConstraintKind.SchemaScope, domain.Qualifier!.Append(candidate))));
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        var expression = element.Get(Expression)!;
        element.Set(Expression, new ExpressionResolver(element, table: null, context, valueType: context.Parent!.Get(DomainKind.Type))
            .Resolve(expression, ScriptPlaces.Take(element).Of(Expression.Name, () => SqlTree.ParseNode(expression))));
    }

    /// <summary>PostgreSQL adds casts to a condition.</summary>
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(context);
        if (ReferenceEquals(definition, IsNotValidated) && source.Get(IsNotValidated) && !context.IsTargetProject)
        {
            // The Target checked every row: it has all that the Source has, and a deployment creates it so. A project cannot say NOT VALID.
            return ComparisonResult.Equal;
        }

        if (!ReferenceEquals(definition, Expression) || source.Get(Expression) is not { } wanted || target.Get(Expression) is not { } current)
        {
            return null;
        }

        var (model, id) = context.IsTargetProject ? (context.Source, source.Id) : (context.Target, target.Id);
        var type = TypeNames.BaseOf(model.ParentOf(id)!.Get(DomainKind.Type)!, model);
        return ExpressionNormalizer.Compare(wanted, current, TypeNames.WithDomains(new(ImmutableDictionary<string, string>.Empty.Add(ExpressionResolver.Value, type)), context));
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
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(before);
        element.Set(Expression, new SqlNames(names).InExpression(element.Get(Expression)));
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER DOMAIN {element.Id.Name.Qualifier!.ToSql()} RENAME CONSTRAINT {SqlIdentifier.Quote(element.Id.Name.Name)} TO {SqlIdentifier.Quote(newId.Name.Name)}", TypeMessages.PlanRenameDomainConstraint(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        var id = difference.Id;
        var (domain, name) = ($"ALTER DOMAIN {id.Name.Qualifier!.ToSql()}", SqlIdentifier.Quote(id.Name.Name));
        var isReplaced = difference.Find(Expression) is not null;
        if (difference.Kind == DifferenceKind.Drop || isReplaced)
        {
            yield return new(id, OperationKind.Drop, $"{domain} DROP CONSTRAINT {SqlIdentifier.Quote(difference.Target!.Id.Name.Name)}", TypeMessages.PlanDropDomainConstraint(id));
        }

        if (difference.Kind == DifferenceKind.Create || isReplaced)
        {
            // It reads all the tables that use the domain.
            yield return new(id, OperationKind.Create, $"{domain} ADD {Definition(difference.Source!)}", TypeMessages.PlanAddDomainConstraint(id)) { RequiresExclusiveLock = true };
            if (difference.Source!.Comment is not null)
            {
                yield return Comment(difference.Source);
            }
        }

        if (difference.Kind != DifferenceKind.Alter || isReplaced)
        {
            yield break;
        }

        if (difference.Find(IsNotValidated) is not null)
        {
            yield return new(id, OperationKind.Alter, $"{domain} VALIDATE CONSTRAINT {name}", TypeMessages.PlanValidateDomainConstraint(id));
        }

        if (difference.Find(ElementProperty.Comment) is not null)
        {
            yield return Comment(difference.Source!);
        }
    }

    /// <summary>The constraint as <c>CREATE DOMAIN</c> and <c>ADD</c> say it.</summary>
    internal static string Definition(Element constraint) => $"CONSTRAINT {SqlIdentifier.Quote(constraint.Id.Name.Name)} CHECK ({constraint.Get(Expression)})";

    private static Operation Comment(Element constraint) => new(
        constraint.Id,
        OperationKind.Alter,
        $"COMMENT ON CONSTRAINT {SqlIdentifier.Quote(constraint.Id.Name.Name)} ON DOMAIN {constraint.Id.Name.Qualifier!.ToSql()} IS {SqlLiteral.Quote(constraint.Comment)}",
        TypeMessages.PlanCommentDomainConstraint(constraint.Id));
}
