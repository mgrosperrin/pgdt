using System.Collections;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf;
using PGDT.Catalogs;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Comparison.Normalization;

/// <summary>
/// An SQL expression or query as a tree that does not depend on how it is written: places, redundant parentheses, the
/// aliases of types and the forms that PostgreSQL replaces when it stores an expression are gone.
/// </summary>
/// <remarks>Extend <see cref="Convert"/> with what PostgreSQL rewrites, with a test for each case.</remarks>
/// <param name="Label">What the node is: the name of a node type or of one of its fields.</param>
/// <param name="Value">The content of a leaf.</param>
/// <param name="Children">What it contains, in order.</param>
public sealed record SqlTree(string Label, string? Value, ImmutableArray<SqlTree> Children)
{
    internal const string Boolean = "Boolean";
    internal const string Cast = "Cast";
    internal const string Column = "Column";
    internal const string Decimal = "Decimal";
    internal const string InList = "InList";
    internal const string Integer = "Integer";
    internal const string Literal = "Literal";
    internal const string Name = "Name";
    internal const string Operator = "Operator";
    internal const string Type = "Type";

    private static readonly QualifiedName BlankPadded = new(CatalogPack.SystemSchema, "bpchar");
    private static readonly QualifiedName Numeric = new(CatalogPack.SystemSchema, "numeric");
    private static readonly QualifiedName Interval = new(CatalogPack.SystemSchema, "interval");

    // INTERVAL_MASK in the PostgreSQL sources: a bit for each unit.
    private static readonly FrozenDictionary<string, string> IntervalUnits = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["4"] = " year",
        ["2"] = " month",
        ["8"] = " day",
        ["1024"] = " hour",
        ["2048"] = " minute",
        ["4096"] = " second",
        ["6"] = " year to month",
        ["1032"] = " day to hour",
        ["3080"] = " day to minute",
        ["7176"] = " day to second",
        ["3072"] = " hour to minute",
        ["7168"] = " hour to second",
        ["6144"] = " minute to second",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Reads an expression or a query.</summary>
    /// <returns><see langword="null"/> when the parser cannot read it: a syntax of a later version, for example.</returns>
    public static SqlTree? Parse(string sql) => ParseNode(sql) is { } node ? Convert(node) : null;

    /// <summary>The text in the usual layout, or as it is when the parser cannot read it.</summary>
    public static string Format(string sql) => ParseNode(sql) is { } node ? PostgresSqlParser.Instance.Deparse(node) : sql;

    /// <summary>
    /// Whether two trees are the same but for casts that only one of them has, which PostgreSQL can have added. Two casts
    /// to other types at the same place are not.
    /// </summary>
    public bool EqualsButForAddedCasts(SqlTree other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (!DeepRecursion.HasRoom)
        {
            return Elsewhere(this, other);
        }

        return (Label == Cast, other.Label == Cast) switch
        {
            (true, true) when Children[1].Value == other.Children[1].Value => Children[0].EqualsButForAddedCasts(other.Children[0]),
            (true, true) => (Children[0].Label == Cast && Children[0].EqualsButForAddedCasts(other))
                || (other.Children[0].Label == Cast && EqualsButForAddedCasts(other.Children[0])),
            (true, false) => Children[0].EqualsButForAddedCasts(other),
            (false, true) => EqualsButForAddedCasts(other.Children[0]),
            _ => (Label == other.Label || (Label is InList or nameof(A_ArrayExpr) && other.Label is InList or nameof(A_ArrayExpr)))
                && Value == other.Value && Children.Length == other.Children.Length
                && Children.Zip(other.Children).All(pair => pair.First.EqualsButForAddedCasts(pair.Second)),
        };
    }

    // Apart, so that the usual case does not create a delegate.
    private static bool Elsewhere(SqlTree left, SqlTree right) => DeepRecursion.Run(() => left.EqualsButForAddedCasts(right));

    /// <inheritdoc />
    public bool Equals(SqlTree? other) => DeepRecursion.HasRoom
        ? other is not null && Label == other.Label && Value == other.Value && Children.AsSpan().SequenceEqual(other.Children.AsSpan())
        : EqualsElsewhere(other);

    private bool EqualsElsewhere(SqlTree? other) => DeepRecursion.Run(() => Equals(other));

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Label, Value, Children.Length);

    /// <summary>For tests and debugging.</summary>
    public override string ToString() => Label + (Value is null ? "" : $":{Value}") + (Children.IsEmpty ? "" : $"({string.Join(", ", Children)})");

    /// <summary>The parse tree of an expression or a query, or <see langword="null"/> when the parser cannot read it.</summary>
    public static IMessage? ParseNode(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (One(sql) is SelectStmt query)
        {
            return query;
        }

        // The result must be one expression: "1, 2" and "1 FROM t" are not.
        var value = Single($"SELECT ({sql}\n)");
        return value is RowExpr { RowFormat: CoercionForm.CoerceImplicitCast } && Single($"SELECT {sql}") is null ? null : value;

        static IMessage? Single(string query) =>
            One(query) is SelectStmt { TargetList: [{ ResTarget: { Val: { } value, Name: "" } }], FromClause.Count: 0 } ? value.Unwrap() : null;

        static IMessage? One(string text) => PostgresSqlParser.Instance.ParseScript(SourceText.From(text)) is { Errors.Count: 0, Statements: [var statement] }
            ? statement.Statement
            : null;
    }

    private static SqlTree Convert(IMessage node)
    {
        if (!DeepRecursion.HasRoom)
        {
            return ConvertElsewhere(node);
        }

        switch (node is Node wrapper ? wrapper.Unwrap() : node)
        {
            case null:
                return new(nameof(Node), null, []);

            case TypeName type:
                return new(Type, NameOf(type), []);

            case TypeCast cast:
                return ConvertCast(Convert(cast.Arg), NameOf(cast.TypeName));

            case A_Const { Isnull: false, ValCase: A_Const.ValOneofCase.Ival } constant:
                return new(Integer, constant.Ival.Ival.ToString(CultureInfo.InvariantCulture), []);

            case A_Const { Isnull: false, ValCase: A_Const.ValOneofCase.Boolval } constant:
                return new(Boolean, constant.Boolval.Boolval ? "true" : "false", []);

            case A_Const { Isnull: false, ValCase: A_Const.ValOneofCase.Fval } constant:
                return new(Decimal, constant.Fval.Fval, []);

            case A_Const { Isnull: false, ValCase: A_Const.ValOneofCase.Sval } constant:
                return new(Literal, constant.Sval.Sval, []);

            // The last name, then what qualifies it: PostgreSQL adds the table.
            case ColumnRef column when column.Fields.All(field => field.NodeCase == Node.NodeOneofCase.String):
                return new(Column, NameOf(column.Fields), []);

            case FuncCall function:
                return new(nameof(FuncCall), null, [new(Name, NameOf(function.Funcname), []), .. Fields(function, FuncCall.FuncnameFieldNumber, FuncCall.FuncformatFieldNumber)]);

            case BoolExpr { Boolop: BoolExprType.AndExpr or BoolExprType.OrExpr } boolean:
                return Combine(boolean.Boolop.ToString(), boolean.Args.Select(Convert));

            case A_Expr expression:
                return ConvertOperator(expression);

            case var other:
                return new(other.Descriptor.Name, null, [.. Fields(other)]);
        }
    }

    private static SqlTree ConvertElsewhere(IMessage node) => DeepRecursion.Run(() => Convert(node));

    /// <summary>Whether a function has the name of a type of PostgreSQL.</summary>
    internal static bool IsTypeName(string name) =>
        QualifiedName.TryParse(name, out var parsed) && parsed.Parts.Length == 1 && CatalogPacks.PostgreSql(PostgresSqlParser.GrammarVersion).FindTypes(new(CatalogPack.SystemSchema, parsed.Name)).IsFound;

    private static SqlTree ConvertCast(SqlTree argument, string type)
    {
        argument = (argument, type) switch
        {
            ({ Label: Literal, Value: { } json }, "jsonb") => argument with { Value = Canonical(json) },

            // PostgreSQL does not write the schema of its own tables.
            ({ Label: Literal, Value: { } relation }, "regclass") when relation.StartsWith(CatalogPack.SystemSchema + ".", StringComparison.Ordinal) =>
                argument with { Value = relation[(CatalogPack.SystemSchema.Length + 1)..] },
            _ => argument,
        };

        // PostgreSQL writes -1 as '-1'::integer.
        if (type == "integer" && argument is { Label: Literal, Value: { } text }
            && int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
        {
            return new(Integer, number.ToString(CultureInfo.InvariantCulture), []);
        }

        // The same for a number that is too big for an integer, or that is not whole.
        if (argument is { Label: Literal, Value: { } digits } && decimal.TryParse(digits, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _)
            && (type == "numeric" ? digits.Contains('.', StringComparison.Ordinal) || !long.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)
                : type == "bigint" && !digits.Contains('.', StringComparison.Ordinal) && !int.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)))
        {
            return new(Decimal, digits, []);
        }

        var isSame = argument is { Label: Cast } && argument.Children[1].Value == type;
        return isSame ? argument : new(Cast, null, [argument, new(Type, type, [])]);
    }

    /// <summary>jsonb does not keep spaces, the order of the keys, nor a key that is there twice.</summary>
    private static string Canonical(string json)
    {
        try
        {
            return Sort(JsonNode.Parse(json, documentOptions: new() { AllowDuplicateProperties = false }))?.ToJsonString() ?? "null";
        }
        catch (JsonException)
        {
            return json;
        }

        static JsonNode? Sort(JsonNode? node) => node switch
        {
            JsonObject item => new JsonObject(item.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => KeyValuePair.Create(entry.Key, Sort(entry.Value)))),
            JsonArray items => new JsonArray([.. items.Select(Sort)]),
            _ => node?.DeepClone(),
        };
    }

    /// <summary>Some forms of operators are other ones once PostgreSQL has read them.</summary>
    private static SqlTree ConvertOperator(A_Expr expression)
    {
        var name = string.Join('.', Parts(expression.Name));
        var left = expression.Lexpr is null ? null : Convert(expression.Lexpr);
        switch (expression.Kind)
        {
            case A_Expr_Kind.AexprBetween:
                return Combine(nameof(BoolExprType.AndExpr), Bounds(">=", "<="));

            case A_Expr_Kind.AexprNotBetween:
                return Combine(nameof(BoolExprType.OrExpr), Bounds("<", ">"));

            case A_Expr_Kind.AexprIn when expression.Rexpr.List is { } list:
                // The type of IN comes from both sides, and the one of an array only from its elements: x IN ('a ') can
                // ignore the space where x = ANY (ARRAY['a ']) does not.
                ImmutableArray<SqlTree> items = [.. list.Items.Select(Convert)];
                var array = new SqlTree(items.All(item => item.Label == Integer) ? nameof(A_ArrayExpr) : InList, null, [new("elements", null, items)]);
                return Apply(name == "=" ? nameof(A_Expr_Kind.AexprOpAny) : nameof(A_Expr_Kind.AexprOpAll), name, left, array);

            // LIKE is the operator ~~.
            case A_Expr_Kind.AexprLike or A_Expr_Kind.AexprIlike:
                return Apply(nameof(A_Expr_Kind.AexprOp), name, left, Convert(expression.Rexpr));

            default:
                return Apply(expression.Kind.ToString(), name, left, expression.Rexpr is null ? null : Convert(expression.Rexpr));
        }

        IEnumerable<SqlTree> Bounds(string lower, string upper) => expression.Rexpr.List.Items.Zip([lower, upper])
            .Select(bound => Apply(nameof(A_Expr_Kind.AexprOp), bound.Second, left, Convert(bound.First)));

        static SqlTree Apply(string kind, string name, SqlTree? left, SqlTree? right) =>
            new(kind, null, [new(Operator, name, []), .. left is null ? [] : new[] { left }, .. right is null ? [] : new[] { right }]);
    }

    /// <summary><c>(a AND b) AND c</c> is <c>a AND b AND c</c>.</summary>
    private static SqlTree Combine(string label, IEnumerable<SqlTree> operands) =>
        new(label, null, [.. operands.SelectMany(operand => operand.Label == label ? operand.Children : [operand])]);

    /// <summary>The fields of a node that have a value, except places.</summary>
    private static IEnumerable<SqlTree> Fields(IMessage node, params int[] except)
    {
        foreach (var field in node.Descriptor.Fields.InFieldNumberOrder())
        {
            if (field.Name.EndsWith("location", StringComparison.Ordinal) || field.Name is "stmt_len" or "list_start" or "list_end" || except.Contains(field.FieldNumber))
            {
                continue;
            }

            switch (field.Accessor.GetValue(node))
            {
                case IList { Count: > 0 } list:
                    yield return new(field.Name, null, [.. list.Cast<object>().Select(item => item is IMessage message ? Convert(message) : Leaf(item))]);
                    break;
                case IList or null:
                    break;
                case IMessage message:
                    yield return new(field.Name, null, [Convert(message)]);
                    break;
                case var value when field.ContainingOneof is not null || !IsDefault(value):
                    yield return new(field.Name, Leaf(value).Value, []);
                    break;
            }
        }

        static SqlTree Leaf(object value) => new("value", System.Convert.ToString(value, CultureInfo.InvariantCulture), []);

        static bool IsDefault(object value) => value switch
        {
            string text => text.Length == 0,
            bool flag => !flag,
            Enum item => System.Convert.ToInt32(item, CultureInfo.InvariantCulture) == 0,
            _ => System.Convert.ToDouble(value, CultureInfo.InvariantCulture) == 0,
        };
    }

    /// <summary>A name without <c>pg_catalog</c>, which nothing can hide.</summary>
    private static string[] Parts(IEnumerable<Node> names)
    {
        string[] parts = [.. names.Select(name => name.String.Sval)];
        return parts.Length > 1 && parts[0] == CatalogPack.SystemSchema ? parts[1..] : parts;
    }

    private static string NameOf(IEnumerable<Node> names) => new QualifiedName([.. Parts(names)]).ToString();

    /// <summary>The name of a type as PostgreSQL writes it, with its length and other modifiers.</summary>
    public static string NameOf(TypeName type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var name = new QualifiedName([.. type.Names.Select(part => part.String.Sval)]);
        if (name.Parts.Length == 1 && CatalogPacks.PostgreSql(PostgresSqlParser.GrammarVersion).FindTypes(new(CatalogPack.SystemSchema, name.Name)).IsFound)
        {
            name = new(CatalogPack.SystemSchema, name.Name);
        }

        // The name of an array type is the one of its elements after _.
        var isArray = type.ArrayBounds.Count > 0;
        if (name is { Parts: [CatalogPack.SystemSchema, ['_', .. { } element]] } && CatalogPacks.PostgreSql(PostgresSqlParser.GrammarVersion).FindTypes(new(CatalogPack.SystemSchema, element)).IsFound)
        {
            (name, isArray) = (new(CatalogPack.SystemSchema, element), true);
        }

        // character alone means character(1), so a type without a length keeps its other name.
        var text = name.Equals(BlankPadded) && type.Typmods.Count == 0 ? BlankPadded.Name : SqlTypeNames.ToDisplay(name);
        ImmutableArray<string?> modifiers = [.. type.Typmods.Select(modifier => Convert(modifier).Value)];

        // The first modifier of interval is a set of units.
        if (name.Equals(Interval) && modifiers is [{ } units, ..])
        {
            text += IntervalUnits.GetValueOrDefault(units);
            modifiers = modifiers.RemoveAt(0);
        }

        // Without a scale, there is none.
        if (name.Equals(Numeric) && modifiers.Length == 1)
        {
            modifiers = modifiers.Add("0");
        }

        if (!modifiers.IsEmpty)
        {
            // timestamp(3) with time zone
            var position = text.IndexOf(" with", StringComparison.Ordinal);
            text = text.Insert(position < 0 ? text.Length : position, $"({string.Join(',', modifiers)})");
        }

        // PostgreSQL does not keep the number of dimensions, nor their size.
        return $"{(type.Setof ? "SETOF " : "")}{text}{(type.PctType ? "%TYPE" : "")}{(isArray ? "[]" : "")}";
    }
}
