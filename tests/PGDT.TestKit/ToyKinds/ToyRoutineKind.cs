using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.TestKit.ToyKinds;

/// <summary>A routine-like kind: overloads told apart by their signature, and a body that is a text.</summary>
public sealed class ToyRoutineKind : IStatementBinder, ISignatureResolver, IReferenceResolver, IElementPlanner
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "toy-routine";

    /// <summary>Cannot change in place.</summary>
    public static readonly ElementProperty<string?> Returns = ElementProperty.Text("returns", ToyMessages.ToyPropertyReturns());

    /// <summary>Can be replaced.</summary>
    public static readonly ElementProperty<string?> Body = ElementProperty.Text("body", ToyMessages.ToyPropertyBody());

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => ToyMessages.ToyRoutineDisplayName();

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Returns, Body];

    /// <inheritdoc />
    public string DocumentationPage => "concepts.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements =>
        [StatementShape.Of<CreateFunctionStmt>(ObjectType.ObjectFunction), StatementShape.Of<CommentStmt>(ObjectType.ObjectFunction)];

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        if (statement.Statement is CommentStmt comment)
        {
            var target = comment.Object.ObjectWithArgs;
            context.Supplement(
                new(KindId, new([.. target.Objname.Select(part => part.String.Sval)]), string.Join(", ", target.Objargs.Select(node => Toy.TypeText(node.TypeName)))),
                statement.Span).Comment = comment.Comment;
            return;
        }

        var create = (CreateFunctionStmt)statement.Statement;
        ImmutableArray<string> name = [.. create.Funcname.Select(part => part.String.Sval)];
        var signature = string.Join(", ", create.Parameters
            .Select(node => node.FunctionParameter)
            .Where(parameter => parameter.Mode is FunctionParameterMode.FuncParamDefault or FunctionParameterMode.FuncParamIn)
            .Select(parameter => Toy.TypeText(parameter.ArgType)));

        context.Define(new(KindId, name.Length == 1 ? context.QualifyNew(null, name[0]) : new(name), signature), statement.Span)
            .Set(Returns, Toy.TypeText(create.ReturnType))
            .Set(Body, create.Options.Select(node => node.DefElem).First(option => option.Defname == "as").Arg.List.Items[0].String.Sval);
    }

    /// <inheritdoc />
    public string ResolveSignature(string signature, ResolutionContext context) => string.Join(", ", signature.Split(", ")
        .Select(type => QualifiedName.TryParse(type, out var name) && context.Find(name, Toy.Relation) is [var relation, ..]
            ? relation.Name.ToString()
            : type));

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        // The row type of a table: the table must exist first.
        var returns = element.Get(Returns)!.Replace("SETOF ", "", StringComparison.Ordinal);
        if (QualifiedName.TryParse(returns, out var type))
        {
            AddDependencies(type, DependencyKind.Normal);
        }

        // PostgreSQL does not check the body when it creates the routine.
        foreach (var range in Nodes<RangeVar>(element.Get(Body)!))
        {
            AddDependencies(Toy.NameOf(range), DependencyKind.Soft);
        }

        foreach (var routine in CalledRoutines(element.Get(Body)!))
        {
            foreach (var overload in context.FindAll(routine, KindId))
            {
                context.AddDependency(element.Id, overload, DependencyKind.Soft, location: element.Origin);
            }
        }

        void AddDependencies(QualifiedName name, DependencyKind kind)
        {
            foreach (var table in context.Find(name, Toy.Relation))
            {
                context.AddDependency(element.Id, table, kind, location: element.Origin);
            }
        }
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        var id = difference.Id;
        var mustRecreate = difference.Find(Returns) is not null;
        var reason = mustRecreate ? ToyMessages.ToyPlanReturnTypeChanged() : null;
        if (difference.Kind == DifferenceKind.Drop || mustRecreate)
        {
            yield return new(id, OperationKind.Drop, $"DROP FUNCTION {id.Name.ToSql()}({id.Signature})", ToyMessages.ToyPlanDrop(DisplayName, id))
            {
                Reason = reason,
            };
        }

        if (difference.Source is { } routine && (difference.Kind == DifferenceKind.Create || mustRecreate || difference.Find(Body) is not null))
        {
            var isReplaced = difference.Kind == DifferenceKind.Alter && !mustRecreate;
            yield return new(id, isReplaced ? OperationKind.Replace : OperationKind.Create,
                $"CREATE {(isReplaced ? "OR REPLACE " : "")}FUNCTION {id.Name.ToSql()}({id.Signature}) RETURNS {routine.Get(Returns)} LANGUAGE sql AS $toy${routine.Get(Body)}$toy$",
                isReplaced ? ToyMessages.ToyPlanAlter(DisplayName, id) : ToyMessages.ToyPlanCreate(DisplayName, id))
            {
                Reason = reason,
            };
        }
    }

    internal static IEnumerable<QualifiedName> CalledRoutines(string sql) => Nodes<FuncCall>(sql)
        .Select(call => new QualifiedName([.. call.Funcname.Select(part => part.String.Sval)]));

    internal static IEnumerable<T> Nodes<T>(string sql) => PostgresSqlParser.Instance.ParseScript(SourceText.From(sql))
        .Statements.SelectMany(statement => statement.Node.Descendants()).OfType<T>();
}
