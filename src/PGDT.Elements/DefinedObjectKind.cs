using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Types;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements;

/// <summary>
/// The base of the kinds that one statement creates and that hold no data: PostgreSQL changes little more than their
/// names, and creates them again for the rest. Such a kind says how to read and to write its statement.
/// </summary>
public abstract class DefinedObjectKind : IElementKind, IStatementBinder, ICatalogReader, IElementPlanner, IElementRenamer
{
    /// <inheritdoc />
    public abstract string Id { get; }

    /// <inheritdoc />
    public abstract Message DisplayName { get; }

    /// <inheritdoc />
    public virtual string NameScope => Id;

    /// <inheritdoc />
    public abstract ImmutableArray<ElementProperty> Properties { get; }

    /// <inheritdoc />
    public virtual string DocumentationPage => "objects/other-objects.md";

    /// <inheritdoc />
    public abstract ImmutableArray<StatementShape> Statements { get; }

    /// <inheritdoc />
    public abstract ImmutableArray<CatalogQuery> Queries { get; }

    /// <summary>The words for the object after <c>CREATE</c>, <c>ALTER</c> and <c>DROP</c>.</summary>
    protected abstract string Statement { get; }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        if (statement.Statement is CommentStmt comment)
        {
            BindComment(comment, statement, context);
        }
        else
        {
            BindDefinition(statement, context);
        }
    }

    /// <inheritdoc />
    public virtual bool CanMove(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Id.Name.Parts.Length > 1;
    }

    /// <inheritdoc />
    public virtual IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER {Statement} {NameOf(element)} RENAME TO {SqlIdentifier.Quote(newId.Name.Name)}", ElementMessages.PlanObjectRename(element.Id, DisplayName, newId))];
    }

    /// <inheritdoc />
    public virtual IEnumerable<Operation> Move(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER {Statement} {NameOf(element)} SET SCHEMA {SqlIdentifier.Quote(newId.Name.Parts[0])}", ElementMessages.PlanObjectMove(element.Id, DisplayName, newId))];
    }

    /// <summary>Whether PostgreSQL has a statement that changes a property in place.</summary>
    protected virtual bool CanAlter(ElementProperty definition, Difference difference) => false;

    /// <inheritdoc />
    public virtual bool MustReplace(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        return Properties.Any(property => difference.Find(property) is { IsUnverifiable: false } && !CanAlter(property, difference));
    }

    /// <inheritdoc />
    public virtual ReplacedElement? SetAside(Difference difference, PlanningContext context) => null;

    /// <summary>Gives the old version another name, so that what uses it can go to the new one.</summary>
    protected ReplacedElement RenameAside(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        var current = difference.Target!;
        var name = TypeNames.FindFree(current.Id.Name, context);
        return new(current.ToBuilder().WithId(new(current.Id.Kind, name)).Build(),
        [
            new(difference.Id, OperationKind.Alter, $"ALTER {Statement} {NameOf(current)} RENAME TO {SqlIdentifier.Quote(name.Name)}", ElementMessages.PlanObjectSetAside(current.Id, DisplayName, name))
            {
                Reason = difference.Recreation ?? ElementMessages.ReasonObjectReplaced(),
            },
        ]);
    }

    /// <inheritdoc />
    public virtual IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        var id = difference.Id;
        if (difference.Kind == DifferenceKind.Drop)
        {
            yield return new(id, OperationKind.Drop, $"DROP {Statement} {NameOf(difference.Target!)}", ElementMessages.PlanObjectDrop(id, DisplayName));
            yield break;
        }

        var wanted = difference.Source!;
        if (difference.Kind == DifferenceKind.Create)
        {
            foreach (var sql in GetDefinition(wanted, context))
            {
                yield return new(id, OperationKind.Create, sql, ElementMessages.PlanObjectCreate(id, DisplayName));
            }
        }
        else
        {
            foreach (var sql in GetChanges(difference, context))
            {
                yield return new(id, OperationKind.Alter, sql, ElementMessages.PlanObjectAlter(id, DisplayName));
            }
        }

        if (difference.Kind == DifferenceKind.Create ? wanted.Comment is not null : difference.Find(ElementProperty.Comment) is not null)
        {
            yield return new(id, OperationKind.Alter, $"COMMENT ON {Statement} {NameOf(wanted)} IS {SqlLiteral.Quote(wanted.Comment)}", ElementMessages.PlanObjectComment(id, DisplayName));
        }
    }

    /// <summary>Reads the statement that creates the object.</summary>
    protected abstract void BindDefinition(ParsedStatement statement, BindingContext context);

    /// <summary>Reads <c>COMMENT ON</c>.</summary>
    protected virtual void BindComment(CommentStmt comment, ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(comment);
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var name = comment.Object.List is { } list ? new QualifiedName([.. list.Items.Select(item => item.String.Sval)]) : new QualifiedName(comment.Object.String.Sval);
        context.Supplement(new(NameScope, name) { Kind = Id }, statement.GetNameSpanAfter(Statement.Split(' ')[^1])).Comment = comment.Comment;
    }

    /// <summary>The statements that create the object, without its comment: the first one is enough for it to exist.</summary>
    protected abstract IEnumerable<string> GetDefinition(Element element, PlanningContext context);

    /// <summary>The statements for what <see cref="CanAlter"/> accepts.</summary>
    protected virtual IEnumerable<string> GetChanges(Difference difference, PlanningContext context) => [];

    /// <summary>The object in a statement.</summary>
    protected virtual string NameOf(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Id.Name.ToSql();
    }
}
