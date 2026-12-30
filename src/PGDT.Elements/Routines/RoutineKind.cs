using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Schemas;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Routines;

/// <summary>What functions and procedures share. Their id has the types of their input arguments.</summary>
public abstract class RoutineKind : IStatementBinder, ISignatureResolver, IReferenceResolver, IElementValidator, IPropertyComparer, IElementPlanner, IElementRenamer, INameRewriter
{
    private protected RoutineKind(string id) => Id = id;

    /// <inheritdoc />
    public string Id { get; }

    /// <inheritdoc />
    public abstract Message DisplayName { get; }

    /// <inheritdoc />
    public void Validate(Element element, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        TriggerRows.Validate(element, context);
    }

    /// <inheritdoc />
    public string NameScope => RoutineDefinition.Scope;

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => RoutineDefinition.Properties;

    /// <inheritdoc />
    public string DocumentationPage => "objects/routines.md";

    /// <inheritdoc />
    public abstract ImmutableArray<StatementShape> Statements { get; }

    /// <summary>The key word of the statements.</summary>
    private protected string Word => Id == ProcedureKind.KindId ? "PROCEDURE" : "FUNCTION";

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        if (statement.Statement is CommentStmt comment)
        {
            var (kind, word) = comment.Objtype == ObjectType.ObjectRoutine ? (null, "ROUTINE") : (Id, Word);
            context.Supplement(RoutineBinder.TargetOf(comment.Object.ObjectWithArgs, kind), statement.GetNameSpanAfter(word)).Comment = comment.Comment;
            return;
        }

        RoutineBinder.Bind((CreateFunctionStmt)statement.Statement, Id, statement, context);
    }

    /// <inheritdoc />
    public string ResolveSignature(string signature, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(signature);
        ArgumentNullException.ThrowIfNull(context);
        return RoutineResolver.ResolveSignature(signature, context);
    }

    /// <inheritdoc />
    public string RenameInSignature(string signature, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(signature);
        ArgumentNullException.ThrowIfNull(names);
        var sql = new SqlNames(names);
        return string.Join(", ", RoutineDefinition.Split(signature).Select(type => sql.InType(type)));
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        RoutineResolver.Resolve(element, context);
    }

    /// <inheritdoc />
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context) =>
        RoutineComparison.Compare(definition, source, target, context);

    /// <summary>The same function again changes nothing.</summary>
    public bool CanSetAgain(ElementProperty definition) => ReferenceEquals(definition, RoutineDefinition.Arguments) || ReferenceEquals(definition, RoutineDefinition.SqlBody);

    /// <inheritdoc />
    public bool MustReplace(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        return RoutineComparison.MustReplace(difference.Source!, difference.Target!);
    }

    /// <inheritdoc />
    public bool CanMove(Element element) => true;

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER {Word} {RoutineDefinition.NameToSql(element.Id)} RENAME TO {SqlIdentifier.Quote(newId.Name.Name)}", RoutineMessages.PlanRenameRoutine(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Move(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER {Word} {RoutineDefinition.NameToSql(element.Id)} SET SCHEMA {SqlIdentifier.Quote(newId.Name.Parts[0])}", RoutineMessages.PlanMoveRoutine(element.Id, newId))];
    }

    /// <summary>PostgreSQL does not change the text of a body: the comparison then finds that it is another one.</summary>
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(before);
        var sql = new SqlNames(names);
        element.Set(RoutineDefinition.Arguments, RoutineArgument.ToValue(RoutineArgument.Read(element.Get(RoutineDefinition.Arguments))
                .Select(argument => argument with { Type = sql.InType(argument.Type), Default = sql.InExpression(argument.Default, argument.Type) })))
            .Set(RoutineDefinition.Returns, sql.InType(element.Get(RoutineDefinition.Returns)))
            .Set(RoutineDefinition.Transforms, [.. element.Get(RoutineDefinition.Transforms).Select(type => sql.InType(type))])
            .Set(RoutineDefinition.Support, sql.InName(RoutineDefinition.Scope, element.Get(RoutineDefinition.Support)))
            .Set(RoutineDefinition.SqlBody, RoutineResolver.Rewrite(before, element.Id, names));
    }

    /// <inheritdoc />
    public void ReadTexts(ElementBuilder element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (element.Get(RoutineDefinition.Language) == "sql" && element.Get(RoutineDefinition.Body) is not null)
        {
            element.Set(RoutineDefinition.Body, null).Set(RoutineDefinition.SqlBody, element.Get(RoutineDefinition.ResolvedBody));
        }

        var settings = element.Get(RoutineDefinition.Settings);
        if (element.Get(RoutineDefinition.DeclaredTypes) is { IsEmpty: false } types)
        {
            // Another name only changes the types: they are compared with the settings, which nothing else calls like this.
            settings = settings.SetItem("declared types", new PropertyValue.List([.. types.Select(type => new PropertyValue.Reference(type))]));
            element.Set(RoutineDefinition.Body, element.Get(RoutineDefinition.ResolvedBody)).Set(RoutineDefinition.Settings, settings);
        }

        // The search path has the names of schemas, or an empty text for no schema at all.
        if (settings.GetValueOrDefault(RoutineSettings.SearchPath) is PropertyValue.List path)
        {
            var schemas = new PropertyValue.List([.. path.Items.Select(schema => schema.ToString() is { Length: > 0 } name ? new PropertyValue.Reference(new(SchemaKind.KindId, new QualifiedName(name))) : schema)]);
            element.Set(RoutineDefinition.Settings, settings.SetItem(RoutineSettings.SearchPath, schemas));
        }
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        return RoutinePlan.Plan(difference, Word);
    }
}
