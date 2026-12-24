using System.Globalization;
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

        return left.Equals(right) || (types is not null && new AddedCasts(types).Remove(left).Equals(new AddedCasts(types).Remove(right))) ? ComparisonResult.Equal
            : FindDifference(left, right) == true || (ContentOf(left) is { } content && ContentOf(right) is { } other && !content.SetEquals(other)) ? ComparisonResult.Different
            : ComparisonResult.Unverifiable;
    }

    /// <summary>
    /// The columns, the functions and the number of constants of an expression, each with how many there are. Whatever
    /// shape PostgreSQL gives to an expression, it keeps them. NULL does not count: a CASE without ELSE gets one.
    /// </summary>
    /// <returns><see langword="null"/> for a query, where PostgreSQL replaces <c>*</c> and <c>ORDER BY 1</c>.</returns>
    private static HashSet<(string Label, string? Name, int Count)>? ContentOf(SqlTree tree)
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
                case SqlTree.Boolean or SqlTree.Decimal or SqlTree.Integer or SqlTree.Literal:
                    found.Add((SqlTree.Literal, null));
                    break;

                // PostgreSQL writes both bounds twice.
                case nameof(A_Expr_Kind.AexprBetweenSym) or nameof(A_Expr_Kind.AexprNotBetweenSym) or nameof(SelectStmt) or nameof(A_Star):
                    return null;
            }

            foreach (var child in node.Children)
            {
                next.Push(child);
            }
        }

        return [.. found.CountBy(item => item).Select(item => (item.Key.Label, item.Key.Name, item.Value))];
    }

    private static string LastPart(string name) => QualifiedName.TryParse(name, out var parsed) ? parsed.Name : name;

    private static bool? FindDifferenceElsewhere(SqlTree left, SqlTree right) => DeepRecursion.Run(() => FindDifference(left, right));

    /// <summary>
    /// Whether two trees of the same shape have another column, function, operator or constant at the same place, which
    /// PostgreSQL never changes by itself.
    /// </summary>
    /// <returns><see langword="null"/> when the shapes are not the same, so nobody knows.</returns>
    private static bool? FindDifference(SqlTree left, SqlTree right)
    {
        if (!DeepRecursion.HasRoom)
        {
            return FindDifferenceElsewhere(left, right);
        }

        // A cast on one side only can be one that PostgreSQL added.
        if (left.Label == SqlTree.Cast != (right.Label == SqlTree.Cast))
        {
            return left.Label == SqlTree.Cast ? Uncertain(left.Children[0], right) : Uncertain(left, right.Children[0]);
        }

        if (left.Label != right.Label || left.Children.Length != right.Children.Length)
        {
            return null;
        }

        var result = left.Value != right.Value && left.Label switch
        {
            SqlTree.Boolean or SqlTree.Integer or SqlTree.Literal => true,
            SqlTree.Decimal => decimal.TryParse(left.Value, CultureInfo.InvariantCulture, out var first) && decimal.TryParse(right.Value, CultureInfo.InvariantCulture, out var second) && first != second,
            SqlTree.Column or SqlTree.Name => LastPart(left.Value!) != LastPart(right.Value!),
            SqlTree.Operator => left.Value!.Split('.')[^1] != right.Value!.Split('.')[^1],
            _ => false,
        };
        foreach (var (first, second) in left.Children.Zip(right.Children))
        {
            // PostgreSQL shows a constant as its type writes it: only text stays the same.
            var isRewritten = left.Label == SqlTree.Cast && left.Children[1].Value is not ("text" or "character varying" or "regclass" or "jsonb");
            if ((isRewritten ? Uncertain(first, second) : FindDifference(first, second)) is not { } isDifferent)
            {
                return null;
            }

            result |= isDifferent;
        }

        return result;

        static bool? Uncertain(SqlTree left, SqlTree right) =>
            left.Label == SqlTree.Literal && right.Label is SqlTree.Literal ? false : FindDifference(left, right);
    }
}
