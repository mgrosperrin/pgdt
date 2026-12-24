using System.Globalization;
using System.Text;
using Google.Protobuf;
using PGDT.Comparison.Normalization;
using PGDT.Core.Modeling;
using PgSqlParser;

namespace PGDT.Elements.Indexes;

/// <summary>The names of the columns of an index, which are in the name that PostgreSQL gives to it (<c>ChooseIndexColumnNames</c>).</summary>
internal static class IndexColumnNames
{
    /// <summary>The names together, for an index or a constraint that has one.</summary>
    public static string Join(Element element) =>
        Join(IndexDefinition.KeysOf(element).Select(key => key.Column?.Name.Name ?? Find(key.Expression!)).Concat(element.Get(IndexDefinition.Included).Select(column => column.Name.Name)));

    /// <summary>The names together. One that comes back gets a number.</summary>
    public static string Join(IEnumerable<string> names)
    {
        var found = new List<string>();
        foreach (var name in names)
        {
            var candidate = name;
            for (var number = 1; found.Contains(candidate); number++)
            {
                var suffix = number.ToString(CultureInfo.InvariantCulture);
                candidate = Clip(name, SqlIdentifier.MaximumBytes - suffix.Length) + suffix;
            }

            found.Add(candidate);
        }

        return GeneratedName.Join(found);
    }

    private static string Find(string expression) => SqlTree.ParseNode(expression) is { } node && Find(node) is { Name: { } name } ? name : "expr";

    /// <summary>The name of the result of an expression, as in a query (<c>FigureColnameInternal</c>).</summary>
    /// <returns>The name, and whether it is better than the one of a type around it.</returns>
    private static (string? Name, bool IsStrong) Find(IMessage? node)
    {
        switch (node)
        {
            case Node wrapper:
                return Find(wrapper.Unwrap());
            case ColumnRef column when column.Fields.LastOrDefault(field => field.String is not null) is { } last:
                return (last.String.Sval, true);
            case A_Indirection indirection:
                return indirection.Indirection.LastOrDefault(field => field.String is not null) is { } part ? (part.String.Sval, true) : Find(indirection.Arg);
            case FuncCall function:
                return (function.Funcname[^1].String.Sval, true);
            case A_Expr { Kind: A_Expr_Kind.AexprNullif }:
                return ("nullif", true);
            case TypeCast cast:
                return Find(cast.Arg) is { IsStrong: true } inside ? inside : (cast.TypeName.Names[^1].String.Sval, false);
            case CollateClause collate:
                return Find(collate.Arg);
            case CaseExpr choice:
                return Find(choice.Defresult) is { IsStrong: true } other ? other : ("case", false);
            case A_ArrayExpr:
                return ("array", true);
            case RowExpr:
                return ("row", true);
            case CoalesceExpr:
                return ("coalesce", true);
            case MinMaxExpr extreme:
                return (extreme.Op == MinMaxOp.IsLeast ? "least" : "greatest", true);
            case XmlSerialize:
                return ("xmlserialize", true);
            case XmlExpr { Op: XmlExprOp.IsXmlconcat }:
                return ("xmlconcat", true);
            case XmlExpr { Op: XmlExprOp.IsXmlelement }:
                return ("xmlelement", true);
            case XmlExpr { Op: XmlExprOp.IsXmlforest }:
                return ("xmlforest", true);
            case XmlExpr { Op: XmlExprOp.IsXmlparse }:
                return ("xmlparse", true);
            case XmlExpr { Op: XmlExprOp.IsXmlpi }:
                return ("xmlpi", true);
            case XmlExpr { Op: XmlExprOp.IsXmlroot }:
                return ("xmlroot", true);
            case JsonParseExpr:
                return ("json", true);
            case JsonScalarExpr:
                return ("json_scalar", true);
            case JsonSerializeExpr:
                return ("json_serialize", true);
            case JsonObjectConstructor:
                return ("json_object", true);
            case JsonArrayConstructor or JsonArrayQueryConstructor:
                return ("json_array", true);
            case JsonFuncExpr json:
                return (json.Op switch { JsonExprOp.JsonExistsOp => "json_exists", JsonExprOp.JsonQueryOp => "json_query", JsonExprOp.JsonValueOp => "json_value", _ => null }, true);
            default:
                return (null, false);
        }
    }

    private static string Clip(string text, int bytes)
    {
        var result = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            bytes -= rune.Utf8SequenceLength;
            if (bytes < 0)
            {
                break;
            }

            result.Append(rune);
        }

        return result.ToString();
    }
}
