using System.Collections.Frozen;
using Google.Protobuf;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Comparison.Normalization;

/// <summary>
/// Compares SQL expressions and queries. It says that two of them are the same, or are not, only when it is certain.
/// </summary>
public sealed class ExpressionNormalizer : IPropertyNormalizer
{
    /// <inheritdoc />
    public PropertyComparison Comparison => PropertyComparison.Expression;

    /// <inheritdoc />
    public string Normalize(PropertyValue value) => value is PropertyValue.Sql sql ? SqlTree.Format(sql.Value) : value.ToString()!;

    /// <inheritdoc />
    public ComparisonResult Compare(PropertyValue source, PropertyValue target) =>
        source is PropertyValue.Sql left && target is PropertyValue.Sql right ? Compare(left.Value, right.Value) : ComparisonResult.Different;

    /// <summary>Compares two texts.</summary>
    /// <param name="source">The wanted SQL.</param>
    /// <param name="target">The current SQL.</param>
    /// <param name="types">
    /// For a caller that knows them, the types of the columns. PostgreSQL adds casts to what a script says, such as
    /// <c>'new'::text</c>: with the types, those that it adds do not count.
    /// </param>
    public static ComparisonResult Compare(string source, string target, ExpressionTypes? types = null)
    {
        if (SqlTree.Parse(source) is not { } left || SqlTree.Parse(target) is not { } right)
        {
            return source == target ? ComparisonResult.Equal : ComparisonResult.Unverifiable;
        }

        return Compare(left, right, types, types);
    }

    /// <summary>
    /// Compares two queries that were made to look the same: the star is replaced, and each column says which table it is
    /// from. PostgreSQL then keeps what they have.
    /// </summary>
    /// <param name="source">The wanted query.</param>
    /// <param name="sourceTypes">The types of its columns.</param>
    /// <param name="target">The current query.</param>
    /// <param name="targetTypes">The types of its columns.</param>
    public static ComparisonResult CompareQueries(IMessage source, ExpressionTypes sourceTypes, IMessage target, ExpressionTypes targetTypes) =>
        Compare(SqlTree.Of(source), SqlTree.Of(target), sourceTypes, targetTypes, areQueries: true);

    private static ComparisonResult Compare(SqlTree left, SqlTree right, ExpressionTypes? sourceTypes, ExpressionTypes? targetTypes, bool areQueries = false)
    {
        // Without the casts that PostgreSQL adds, more is certain.
        var result = IsDifferent(left, right, null);
        if (result is null && sourceTypes is not null && targetTypes is not null)
        {
            result = IsDifferent(new AddedCasts(sourceTypes).Remove(left), new AddedCasts(targetTypes).Remove(right), null);
        }

        return result == false ? ComparisonResult.Equal
            : result == true || (ContentOf(left, areQueries) is { } content && ContentOf(right, areQueries) is { } other && !AreSame(content, other)) ? ComparisonResult.Different
            : ComparisonResult.Unverifiable;
    }

    // The parts of a query that PostgreSQL keeps as they are, with their words.
    private static readonly FrozenSet<string> Clauses = FrozenSet.Create(StringComparer.Ordinal,
        nameof(CommonTableExpr), nameof(GroupingSet), nameof(JoinExpr), nameof(LockingClause), nameof(RangeFunction), nameof(RangeSubselect), nameof(RangeTableSample), nameof(RangeVar), nameof(SortBy), nameof(SubLink));

    /// <summary>
    /// The columns, the functions and the number of constants of an expression, each with how many there are. Whatever
    /// shape PostgreSQL gives to an expression, it keeps them. NULL does not count: a CASE without ELSE gets one.
    /// </summary>
    /// <returns><see langword="null"/> for a query, where PostgreSQL replaces <c>*</c> and <c>ORDER BY 1</c>.</returns>
    private static Dictionary<(string Label, string? Name), int>? ContentOf(SqlTree tree, bool isQuery)
    {
        var found = new List<(string Label, string? Name)>();
        var next = new Stack<SqlTree>([tree]);
        while (next.TryPop(out var node))
        {
            switch (node.Label)
            {
                case SqlTree.Column:
                    found.Add((node.Label, LastPart(node.Value!)));
                    break;

                // int4('1') is only another way to write a cast.
                case SqlTree.Name when !SqlTree.IsTypeName(node.Value!):
                    found.Add((node.Label, LastPart(node.Value!)));
                    break;
                case SqlTree.InList:
                    found.Add((node.Label, null));
                    break;
                case SqlTree.Boolean or SqlTree.Decimal or SqlTree.Integer or SqlTree.Literal:
                    found.Add((SqlTree.Literal, null));
                    break;
                case nameof(SelectStmt) or nameof(A_Star) when !isQuery:
                    return null;
                case nameof(BoolExprType.AndExpr) or nameof(BoolExprType.OrExpr) when isQuery:
                    found.Add((node.Label, null));
                    break;
            }

            // The sort of a join, DISTINCT, the direction of a sort: nothing changes them.
            if (isQuery && (node.Label is nameof(BoolExpr) or nameof(FuncCall) or nameof(SelectStmt) || node.Label.StartsWith(nameof(A_Expr_Kind.AexprOp), StringComparison.Ordinal) || Clauses.Contains(node.Label)))
            {
                found.Add((node.Label, null));
                found.AddRange(node.Children.Where(child => child.Label is "distinct_clause" or "window_clause" or "agg_filter" || (child.Children.IsEmpty && child.Value is not null && char.IsAsciiLetterLower(child.Label[0]))).Select(child => ($"{node.Label}.{child.Label}", child.Value)));
            }

            foreach (var child in node.Children)
            {
                next.Push(child);
            }
        }

        return found.CountBy(item => item).ToDictionary();
    }

    /// <summary>For IN with arrays, PostgreSQL writes what is on the left once for each value.</summary>
    private static bool AreSame(Dictionary<(string Label, string? Name), int> left, Dictionary<(string Label, string? Name), int> right)
    {
        var isList = left.Remove((SqlTree.InList, null)) | right.Remove((SqlTree.InList, null));
        return left.Count == right.Count && left.All(item => right.TryGetValue(item.Key, out var count) && (count == item.Value || (isList && item.Key.Label != SqlTree.Literal && !item.Key.Label.Contains('.', StringComparison.Ordinal) && !Clauses.Contains(item.Key.Label))));
    }

    private static string LastPart(string name) => QualifiedName.TryParse(name, out var parsed) ? parsed.Name : name;

    private static bool? IsDifferentElsewhere(SqlTree left, SqlTree right, string? type) => DeepRecursion.Run(() => IsDifferent(left, right, type));

    /// <summary>
    /// Whether two trees have another column, function, operator or constant at the same place, which PostgreSQL never
    /// changes by itself. One is enough, whatever the rest is.
    /// </summary>
    /// <param name="left">A tree.</param>
    /// <param name="right">Another one.</param>
    /// <param name="type">The type that both become, when they are constants and it is certain.</param>
    /// <returns><see langword="false"/> when they are the same, <see langword="null"/> when nobody knows.</returns>
    private static bool? IsDifferent(SqlTree left, SqlTree right, string? type)
    {
        if (!DeepRecursion.HasRoom)
        {
            return IsDifferentElsewhere(left, right, type);
        }

        // A cast on one side only can be one that PostgreSQL added.
        if (left.Label == SqlTree.Cast != (right.Label == SqlTree.Cast))
        {
            var (cast, other) = left.Label == SqlTree.Cast ? (left, right) : (right, left);
            var target = cast.Children[1].Value!;

            // The constant gets the same changes as the one that has the cast.
            other = other.Label != SqlTree.Literal ? other : SqlTree.ConvertCast(other, target) is { Label: SqlTree.Cast } converted ? converted.Children[0] : SqlTree.ConvertCast(other, target);
            return IsDifferent(cast.Children[0], other, target) == true ? true : null;
        }

        if (IsConstant(left) && IsConstant(right))
        {
            return AreConstantsDifferent(left, right, type);
        }

        if (left.Label != right.Label || left.Children.Length != right.Children.Length)
        {
            return null;
        }

        // Two types can read the same value in two texts: interval '1' hour is '01:00:00'::interval.
        if (left.Label == SqlTree.Cast && left.Children[1].Value != right.Children[1].Value && left.Children[0] is { Label: SqlTree.Literal } one && right.Children[0] is { Label: SqlTree.Literal } two)
        {
            return ConstantComparer.AreEqual(left.Children[1].Value!, one.Value!, two.Value!) == false && ConstantComparer.AreEqual(right.Children[1].Value!, one.Value!, two.Value!) == false ? true : null;
        }

        bool? result = left.Value == right.Value ? false : left.Label switch
        {
            SqlTree.Collation or SqlTree.Column or SqlTree.Name => LastPart(WithoutTypes(left.Value)) != LastPart(WithoutTypes(right.Value)) ? true : null,
            SqlTree.Operator => WithoutTypes(left.Value).Split('.')[^1] != WithoutTypes(right.Value).Split('.')[^1] ? true : null,
            _ => null,
        };
        var inside = left.Label == SqlTree.Cast && left.Children[1].Value == right.Children[1].Value ? left.Children[1].Value : null;
        foreach (var (first, second) in left.Children.Zip(right.Children))
        {
            var isDifferent = IsDifferent(first, second, inside);
            result = result == true || isDifferent == true ? true : result is null || isDifferent is null ? null : false;
        }

        return result;
    }

    private static bool IsConstant(SqlTree tree) => tree.Label is SqlTree.Boolean or SqlTree.Decimal or SqlTree.Integer or SqlTree.Literal;

    private static bool? AreConstantsDifferent(SqlTree left, SqlTree right, string? type)
    {
        var (first, second) = (left.Value!, right.Value!);
        if (left.Label == SqlTree.Literal && right.Label == SqlTree.Literal)
        {
            return type is null ? first != second : !ConstantComparer.AreEqual(type, first, second);
        }

        if (left.Label == right.Label && first == second)
        {
            return false;
        }

        // 5 and 5.0 can be of two types.
        var known = left.Label == SqlTree.Boolean || right.Label == SqlTree.Boolean ? "boolean" : "numeric";
        return ConstantComparer.AreEqual(known, first, second) == false ? true : null;
    }

    /// <summary>The name of an operator or of a function without the types that <see cref="AddedCasts"/> writes after it.</summary>
    private static string WithoutTypes(string? name) => name!.EndsWith(')') ? name[..name.IndexOf('(', StringComparison.Ordinal)] : name;
}
