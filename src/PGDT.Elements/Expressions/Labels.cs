using PgSqlParser;

namespace PGDT.Elements.Expressions;

/// <summary>The values of an enumeration in an array.</summary>
internal static class Labels
{
    /// <summary>
    /// The texts of <c>ARRAY['a', 'b']</c> and of <c>'{a,b}'</c>. None for a text with quotes or with arrays inside, which
    /// is not read.
    /// </summary>
    public static IEnumerable<Node> InArray(Node? value) => value switch
    {
        { AArrayExpr: { } array } => array.Elements.SelectMany(item => item.AArrayExpr is null ? item.AConst is { ValCase: A_Const.ValOneofCase.Sval } ? [item] : [] : InArray(item)),
        { AConst.Sval.Sval: ['{', .. { Length: > 0 } items, '}'] } when !items.AsSpan().ContainsAny("{\"\\") =>
            items.Split(',').Select(item => item.Trim()).Where(item => !item.Equals("NULL", StringComparison.OrdinalIgnoreCase)).Select(item => new Node { AConst = new() { Sval = new() { Sval = item } } }),
        _ => [],
    };
}
