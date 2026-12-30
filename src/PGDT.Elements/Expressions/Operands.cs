using System.Collections;
using System.Collections.Immutable;
using Google.Protobuf;
using PGDT.Core.Modeling;
using PgSqlParser;

namespace PGDT.Elements.Expressions;

/// <summary>
/// The forms of comparisons that have no place for the schema of an operator, such as <c>IN</c> and <c>BETWEEN</c>. For the
/// types of an extension, PGDT writes them in the way that PostgreSQL stores them.
/// </summary>
internal static class Operands
{
    /// <summary>What an operator compares: several pairs for two rows.</summary>
    public static IEnumerable<(Node? Left, Node Right)> Of(A_Expr expression) =>
        (expression.Lexpr?.RowExpr, expression.Rexpr.RowExpr) is ({ } left, { } right) && left.Args.Count == right.Args.Count
            ? left.Args.Zip(right.Args, (first, second) => ((Node?)first, second))
            : [(expression.Lexpr, expression.Rexpr)];

    /// <summary>The operator that a form uses, and all that it compares: each value of <c>IN</c>, the two ends of <c>BETWEEN</c>.</summary>
    public static (QualifiedName Operator, IEnumerable<(Node? Left, Node Right)> Pairs) ComparisonsOf(A_Expr expression) => expression switch
    {
        { Kind: A_Expr_Kind.AexprBetween or A_Expr_Kind.AexprNotBetween or A_Expr_Kind.AexprBetweenSym or A_Expr_Kind.AexprNotBetweenSym } => (new(">="), expression.Rexpr.List.Items.Select(item => ((Node?)expression.Lexpr, item))),
        { Kind: A_Expr_Kind.AexprIn, Rexpr.List: { } list } => (new("="), list.Items.Select(item => ((Node?)expression.Lexpr, item))),
        _ => (new([.. expression.Name.Select(part => part.String.Sval)]), Of(expression)),
    };

    /// <summary>The type of what is on the right. <c>ANY</c> compares with each element of an array.</summary>
    public static QualifiedName? TypeOf(A_Expr expression, Node right, CallTypes calls) =>
        expression.Kind is A_Expr_Kind.AexprOpAny or A_Expr_Kind.AexprOpAll ? calls.ElementOf(calls.TypeOf(right)) : calls.TypeOf(right);

    /// <summary>Writes a comparison as several ones, if a type of an extension is in it.</summary>
    /// <returns><see langword="null"/> when nothing has to change.</returns>
    public static Node? Split(A_Expr expression, CallTypes calls) => expression switch
    {
        { Kind: A_Expr_Kind.AexprBetween or A_Expr_Kind.AexprNotBetween or A_Expr_Kind.AexprBetweenSym or A_Expr_Kind.AexprNotBetweenSym } when HasOwn([expression.Lexpr!, .. expression.Rexpr!.List!.Items], calls) => SplitBetween(expression),
        { Kind: A_Expr_Kind.AexprIn, Rexpr.List: not null } when HasOwn([expression.Lexpr!, .. expression.Rexpr!.List!.Items], calls) => SplitIn(expression, calls),

        // Each column can have its own operator.
        { Kind: A_Expr_Kind.AexprOp, Lexpr.RowExpr: { } left, Rexpr.RowExpr: { } right } when left.Args.Count == right.Args.Count && expression.Name is [{ String: { Sval: "=" or "<>" } }] && HasOwn([expression.Lexpr!, expression.Rexpr!], calls) =>
            Combine(expression.Name[0].String.Sval == "=", left.Args.Zip(right.Args, (first, second) => Compare(first, expression.Name[0].String.Sval, second, expression.Location))),
        _ => null,
    };

    /// <summary>Uses an operator with a schema.</summary>
    /// <returns>Whether the expression has a form with a place for it.</returns>
    public static bool Use(A_Expr expression, QualifiedName name)
    {
        switch (expression.Kind)
        {
            case A_Expr_Kind.AexprOp or A_Expr_Kind.AexprOpAny or A_Expr_Kind.AexprOpAll:
                break;
            case A_Expr_Kind.AexprLike or A_Expr_Kind.AexprIlike or A_Expr_Kind.AexprSimilar:
                expression.Kind = A_Expr_Kind.AexprOp;
                break;
            default:
                return false;
        }

        expression.Name.Clear();
        expression.Name.AddRange(name.Parts.Select(ToNode));
        return true;
    }

    private static Node SplitBetween(A_Expr between)
    {
        var isInside = between.Kind is A_Expr_Kind.AexprBetween or A_Expr_Kind.AexprBetweenSym;
        var (lower, upper) = isInside ? (">=", "<=") : ("<", ">");
        var (first, second) = (between.Rexpr.List.Items[0], between.Rexpr.List.Items[1]);
        return between.Kind is A_Expr_Kind.AexprBetweenSym or A_Expr_Kind.AexprNotBetweenSym ? Combine(!isInside, [Between(first, second), Between(second, first)]) : Between(first, second);

        Node Between(Node low, Node high) => Combine(isInside, [Compare(between.Lexpr, lower, low, between.Location), Compare(between.Lexpr, upper, high, between.Location)]);
    }

    /// <summary>PostgreSQL makes an array of the values, if there are several, and compares each expression that uses a column on its own.</summary>
    private static Node SplitIn(A_Expr expression, CallTypes calls)
    {
        var symbol = expression.Name[^1].String.Sval;
        var isEqual = symbol == "=";
        ImmutableArray<Node> items = [.. expression.Rexpr.List.Items], values = [.. items.Where(item => !UsesColumn(item))];
        if (values.Length < 2 || expression.Lexpr.RowExpr is not null || calls.CommonType(values.Prepend(expression.Lexpr)) is not { } type)
        {
            return Combine(!isEqual, items.Select(item => Compare(expression.Lexpr, symbol, item, expression.Location)));
        }

        var array = new A_ArrayExpr();
        array.Elements.AddRange(values.Select(value =>
        {
            var cast = new TypeCast { Arg = value, TypeName = new() { Typemod = -1 } };
            cast.TypeName.Names.AddRange(type.Parts.Select(ToNode));
            return new Node { TypeCast = cast };
        }));
        var any = Compare(expression.Lexpr, symbol, new() { AArrayExpr = array }, expression.Location);
        any.AExpr.Kind = isEqual ? A_Expr_Kind.AexprOpAny : A_Expr_Kind.AexprOpAll;
        return Combine(!isEqual, items.Where(UsesColumn).Select(item => Compare(expression.Lexpr, symbol, item, expression.Location)).Prepend(any));
    }

    private static bool HasOwn(IEnumerable<Node> nodes, CallTypes calls) =>
        nodes.SelectMany(node => node.RowExpr is { } row ? row.Args : (IEnumerable<Node>)[node]).Any(node => calls.TypeOf(node) is { } type && CallTypes.IsOwn(calls.BaseOf(type)));

    private static bool UsesColumn(Node node)
    {
        var next = new Stack<IMessage>([node]);
        while (next.TryPop(out var message))
        {
            if (message is ColumnRef)
            {
                return true;
            }

            foreach (var value in message.Descriptor.Fields.InDeclarationOrder().Select(field => field.Accessor.GetValue(message)))
            {
                foreach (var child in value is IMessage single ? [single] : value is IList list ? list.OfType<IMessage>() : [])
                {
                    next.Push(child);
                }
            }
        }

        return false;
    }

    private static Node Compare(Node left, string symbol, Node right, int location)
    {
        var comparison = new A_Expr { Kind = A_Expr_Kind.AexprOp, Lexpr = left, Rexpr = right, Location = location };
        comparison.Name.Add(ToNode(symbol));
        return new() { AExpr = comparison };
    }

    private static Node Combine(bool areAll, IEnumerable<Node> comparisons)
    {
        ImmutableArray<Node> all = [.. comparisons];
        if (all is [var only])
        {
            return only;
        }

        var result = new BoolExpr { Boolop = areAll ? BoolExprType.AndExpr : BoolExprType.OrExpr };
        result.Args.AddRange(all);
        return new() { BoolExpr = result };
    }

    private static Node ToNode(string text) => new() { String = new() { Sval = text } };
}
