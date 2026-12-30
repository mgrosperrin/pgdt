using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Google.Protobuf;
using PGDT.Catalogs;
using PGDT.Core.Modeling;
using PGDT.Parsing;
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
public sealed partial record SqlTree(string Label, string? Value, ImmutableArray<SqlTree> Children)
{
    internal const string Boolean = "Boolean";
    private const string JsonPath = "jsonpath";
    internal const string Cast = "Cast";
    internal const string Collation = "Collation";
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

    /// <summary>The same for what is already read.</summary>
    public static SqlTree Of(IMessage node) => Convert(node);

    /// <summary>The text of a constant, with a type or not; <see langword="null"/> for what must be computed.</summary>
    public string? ConstantText => this switch
    {
        { Label: Boolean or Decimal or Integer or Literal } => Value,
        { Label: Cast, Children: [{ Label: Literal, Value: { } text }, ..] } => text,
        _ => null,
    };

    /// <summary>The names of the columns that the tree uses, each as many times as it is there.</summary>
    public IEnumerable<QualifiedName> Columns()
    {
        var next = new Stack<SqlTree>([this]);
        while (next.TryPop(out var node))
        {
            if (node.Label == Column)
            {
                yield return QualifiedName.Parse(node.Value!);
            }

            foreach (var child in node.Children)
            {
                next.Push(child);
            }
        }
    }

    /// <summary>The text in the usual layout, or as it is when the parser cannot read it or write it again.</summary>
    public static string Format(string sql)
    {
        try
        {
            return ParseNode(sql) is { } node ? PostgresSqlParser.Instance.Deparse(node) : sql;
        }
        catch (ArgumentException)
        {
            return sql;
        }
    }

    /// <inheritdoc />
    public bool Equals(SqlTree? other) => DeepRecursion.HasRoom
        ? other is not null && Label == other.Label && Value == other.Value && Children.AsSpan().SequenceEqual(other.Children.AsSpan())
        : EqualsElsewhere(other);

    private bool EqualsElsewhere(SqlTree? other) => DeepRecursion.Run(() => Equals(other));

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Label, Value, Children.Length);

    /// <summary>For tests and debugging.</summary>
    public override string ToString() => Label + (Value is null ? "" : $":{Value}") + (Children.IsEmpty ? "" : $"({string.Join(", ", Children)})");

    private static readonly ConcurrentDictionary<string, IMessage?> Casts = new(StringComparer.Ordinal);

    /// <summary>The parse tree of an expression or a query, or <see langword="null"/> when the parser cannot read it.</summary>
    public static IMessage? ParseNode(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (sql.StartsWith("NULL::", StringComparison.Ordinal))
        {
            // The name of a type. A project has thousands of columns and a few types, and the parser takes longer than
            // all the rest. The callers can change what they get.
            if (!Casts.TryGetValue(sql, out var cast))
            {
                // A language server lives for days, and sees each letter that someone types.
                if (Casts.Count >= 10_000)
                {
                    Casts.Clear();
                }

                Casts[sql] = cast = Read(sql);
            }

            return cast is TypeCast known ? known.Clone() : cast is null ? null : Read(sql);
        }

        return Read(sql);
    }

    private static IMessage? Read(string sql)
    {
        if (One(sql) is SelectStmt query)
        {
            return query;
        }

        // The result must be one expression: "1, 2" and "1 FROM t" are not.
        var value = Single($"SELECT ({sql}\n)");
        return value is RowExpr { RowFormat: CoercionForm.CoerceImplicitCast } && Single($"SELECT {sql}") is null ? null : value;

        static IMessage? Single(string query) =>
            One(query) is SelectStmt { TargetList: [{ ResTarget: { Val: { } value, Name: "" } }], FromClause.Count: 0 } ? value.Unwrap() : null;

        static IMessage? One(string text) => PostgresSqlParser.ParseStatement(text);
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
                // PostgreSQL writes 1e10 with all its digits.
                return constant.Fval.Fval.Contains('e', StringComparison.OrdinalIgnoreCase) && decimal.TryParse(constant.Fval.Fval, NumberStyles.Float, CultureInfo.InvariantCulture, out var power)
                    ? ConvertCast(new(Literal, power.ToString(CultureInfo.InvariantCulture), []), "numeric")

                    // The parser reads 2147483648, which is too big for an integer, before the sign.
                    : new(int.TryParse(constant.Fval.Fval, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) ? Integer : Decimal, constant.Fval.Fval, []);

            case A_Const { Isnull: false, ValCase: A_Const.ValOneofCase.Sval } constant:
                return new(Literal, constant.Sval.Sval, []);

            // b and the bits, or x and hexadecimal digits.
            case A_Const { Isnull: false, ValCase: A_Const.ValOneofCase.Bsval } constant:
                var digits = constant.Bsval.Bsval;
                return ConvertCast(new(Literal, digits[0] == 'x' ? string.Concat(digits[1..].Select(digit => System.Convert.ToInt32(digit.ToString(), 16).ToString("b4", CultureInfo.InvariantCulture))) : digits[1..], []), "bit");

            // (a[1]).b is one path, but (a[1])[2] is not a[1][2].
            case A_Indirection { Arg.AIndirection: { } inner } outer when (inner.Indirection[^1].AIndices is null || outer.Indirection[0].AIndices is null) && inner.Indirection.Count > 0:
                var path = new A_Indirection { Arg = inner.Arg };
                path.Indirection.AddRange([.. inner.Indirection, .. outer.Indirection]);
                return Convert(path);

            case CollateClause collate:
                return new(nameof(CollateClause), null, [new("arg", null, [Convert(collate.Arg)]), new(Collation, NameOf(collate.Collname), [])]);

            // The last name, then what qualifies it: PostgreSQL adds the table.
            case ColumnRef column when column.Fields.All(field => field.NodeCase == Node.NodeOneofCase.String):
                return new(Column, NameOf(column.Fields), []);

            // text(a) is another way to write a::text. PostgreSQL keeps int4(a) when it is a function, which does the same.
            case FuncCall { Args: [var argument], Over: null, AggFilter: null, AggOrder.Count: 0, AggDistinct: false, FuncVariadic: false } conversion when argument.NamedArgExpr is null && NameOf(conversion.Funcname) is var name && IsTypeName(name):
                return ConvertCast(Convert(argument), NameOf(new TypeName { Names = { new Node { String = new() { Sval = CatalogPack.SystemSchema } }, conversion.Funcname[^1] } }));

            case FuncCall function:
                return new(nameof(FuncCall), null, [new(Name, NameOf(function.Funcname), []), .. Fields(function, FuncCall.FuncnameFieldNumber, FuncCall.FuncformatFieldNumber)]);

            // ROW(1, 2) is (1, 2).
            case RowExpr row:
                return new(nameof(RowExpr), null, [.. Fields(row, RowExpr.RowFormatFieldNumber)]);

            case BoolExpr { Boolop: BoolExprType.AndExpr or BoolExprType.OrExpr } boolean:
                return Combine(boolean.Boolop.ToString(), boolean.Args.Select(Convert));

            case A_Expr expression:
                return ConvertOperator(expression);

            // The path is a jsonpath, although nothing says it.
            case JsonFuncExpr { Pathspec: { } } json:
                return new(nameof(JsonFuncExpr), null, [.. Fields(json, JsonFuncExpr.PathspecFieldNumber), new("pathspec", null, [ConvertCast(Convert(json.Pathspec), JsonPath)])]);

            // PostgreSQL gives a name to those that have none.
            case JsonTablePathSpec place:
                return new(nameof(JsonTablePathSpec), place.Name.StartsWith("json_table_path_", StringComparison.Ordinal) ? "" : place.Name, [ConvertCast(Convert(place.String), JsonPath)]);

            // PostgreSQL writes the ELSE NULL that a script leaves out.
            case CaseExpr { Defresult: null } choice:
                return new(nameof(CaseExpr), null, [.. Fields(choice), new("defresult", null, [Convert(new A_Const { Isnull = true })])]);

            case var other:
                return new(other.Descriptor.Name, null, [.. Fields(other)]);
        }
    }

    private static SqlTree ConvertElsewhere(IMessage node) => DeepRecursion.Run(() => Convert(node));

    /// <summary>Whether a function has the name of a type of PostgreSQL.</summary>
    internal static bool IsTypeName(string name) =>
        QualifiedName.TryParse(name, out var parsed) && parsed.Parts.Length == 1 && CatalogPacks.PostgreSql(PostgresSqlParser.GrammarVersion).FindTypes(new(CatalogPack.SystemSchema, parsed.Name)).IsFound;

    internal static SqlTree ConvertCast(SqlTree argument, string type)
    {
        argument = (argument, type) switch
        {
            ({ Label: Literal, Value: { } json }, "jsonb") => argument with { Value = Canonical(json) },
            ({ Label: Literal, Value: { } path }, JsonPath) => argument with { Value = CanonicalPath(path) },

            // PostgreSQL does not write the schema of its own tables.
            ({ Label: Literal, Value: { } relation }, "regclass") when relation.StartsWith(CatalogPack.SystemSchema + ".", StringComparison.Ordinal) =>
                argument with { Value = relation[(CatalogPack.SystemSchema.Length + 1)..] },
            _ => argument,
        };

        // PostgreSQL writes 't'::boolean as true.
        if (type == "boolean" && argument is { Label: Literal, Value: { } word } && ConstantComparer.Truth(word) is { } truth)
        {
            return new(Boolean, truth ? "true" : "false", []);
        }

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

    /// <summary>PostgreSQL writes <c>$.a</c> as <c>$."a"</c>, and has its own spaces.</summary>
    private static string CanonicalPath(string path)
    {
        var parts = path.Split('"');
        for (var index = 0; index < parts.Length; index += 2)
        {
            parts[index] = string.Concat(parts[index].Where(character => !char.IsWhiteSpace(character)));
        }

        // lax is the usual mode.
        parts[0] = parts[0].StartsWith("lax$", StringComparison.Ordinal) ? parts[0][3..] : parts[0];
        return QuotedKey().Replace(string.Join('"', parts), ".$1");
    }

    [GeneratedRegex("\\.\"([A-Za-z_][A-Za-z0-9_]*)\"")]
    private static partial Regex QuotedKey();

    /// <summary>jsonb does not keep spaces, the order of the keys, nor a key that is there twice.</summary>
    internal static string Canonical(string json)
    {
        try
        {
            return Sort(JsonNode.Parse(json, documentOptions: new() { AllowDuplicateProperties = false }))?.ToJsonString() ?? "null";
        }
        // The second one for half of a character, such as "\ud800".
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return json;
        }

        static JsonNode? Sort(JsonNode? node) => node switch
        {
            JsonObject item => new JsonObject(item.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => KeyValuePair.Create(entry.Key, Sort(entry.Value)))),
            JsonArray items => new JsonArray([.. items.Select(Sort)]),
            // It writes 1.0e1 with its digits.
            JsonValue number when number.GetValueKind() == JsonValueKind.Number && number.ToJsonString() is var digits && digits.Contains('e', StringComparison.OrdinalIgnoreCase)
                && decimal.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var power) => JsonValue.Create(power),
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
            // a IS DISTINCT FROM NULL is a IS NOT NULL.
            case A_Expr_Kind.AexprDistinct or A_Expr_Kind.AexprNotDistinct when expression.Rexpr.AConst is { Isnull: true } || expression.Lexpr?.AConst is { Isnull: true }:
                return Convert(new NullTest
                {
                    Arg = expression.Rexpr.AConst is { Isnull: true } ? expression.Lexpr : expression.Rexpr,
                    Nulltesttype = expression.Kind == A_Expr_Kind.AexprDistinct ? NullTestType.IsNotNull : NullTestType.IsNull,
                });

            case A_Expr_Kind.AexprBetween:
                return Combine(nameof(BoolExprType.AndExpr), Bounds(">=", "<="));

            case A_Expr_Kind.AexprNotBetween:
                return Combine(nameof(BoolExprType.OrExpr), Bounds("<", ">"));

            case A_Expr_Kind.AexprBetweenSym:
                return Combine(nameof(BoolExprType.OrExpr), Symmetric(nameof(BoolExprType.AndExpr), ">=", "<="));

            case A_Expr_Kind.AexprNotBetweenSym:
                return Combine(nameof(BoolExprType.AndExpr), Symmetric(nameof(BoolExprType.OrExpr), "<", ">"));

            case A_Expr_Kind.AexprNotDistinct:
                return Convert(new BoolExpr
                {
                    Boolop = BoolExprType.NotExpr,
                    Args = { new Node { AExpr = new() { Kind = A_Expr_Kind.AexprDistinct, Name = { expression.Name }, Lexpr = expression.Lexpr, Rexpr = expression.Rexpr } } },
                });

            // SIMILAR TO is ~ with another pattern.
            case A_Expr_Kind.AexprSimilar:
                return Apply(nameof(A_Expr_Kind.AexprOp), name, left, Convert(expression.Rexpr));

            case A_Expr_Kind.AexprIn when expression.Rexpr.List is { } list:
                return ConvertIn(name, left!, [.. list.Items.Select(Convert)]);

            // LIKE is the operator ~~.
            case A_Expr_Kind.AexprLike or A_Expr_Kind.AexprIlike:
                return Apply(nameof(A_Expr_Kind.AexprOp), name, left, Convert(expression.Rexpr));

            default:
                return Apply(expression.Kind.ToString(), name, left, expression.Rexpr is null ? null : Convert(expression.Rexpr));
        }

        IEnumerable<SqlTree> Bounds(string lower, string upper) => Between(expression.Rexpr.List.Items, lower, upper);

        IEnumerable<SqlTree> Between(IEnumerable<Node> bounds, string lower, string upper) => bounds.Zip([lower, upper])
            .Select(bound => Apply(nameof(A_Expr_Kind.AexprOp), bound.Second, left, Convert(bound.First)));

        IEnumerable<SqlTree> Symmetric(string label, string lower, string upper) =>
            [Combine(label, Between(expression.Rexpr.List.Items, lower, upper)), Combine(label, Between(expression.Rexpr.List.Items.Reverse(), lower, upper))];
    }

    /// <summary>PostgreSQL makes an array of the values, if there are several, and compares each expression that uses a column on its own.</summary>
    private static SqlTree ConvertIn(string name, SqlTree left, ImmutableArray<SqlTree> items)
    {
        ImmutableArray<SqlTree> values = left.Label == nameof(RowExpr) ? [] : [.. items.Where(item => !item.UsesColumn())];
        var comparisons = (values.Length > 1 ? items.Where(item => item.UsesColumn()) : items).Select(item => Apply(nameof(A_Expr_Kind.AexprOp), name, left, item));
        if (values.Length > 1)
        {
            // The type of IN comes from both sides, and the one of an array only from its elements: x IN ('a ') can
            // ignore the space where x = ANY (ARRAY['a ']) does not.
            var array = new SqlTree(values.All(item => item.Label == Integer) ? nameof(A_ArrayExpr) : InList, null, [new("elements", null, values)]);
            comparisons = comparisons.Prepend(Apply(name == "=" ? nameof(A_Expr_Kind.AexprOpAny) : nameof(A_Expr_Kind.AexprOpAll), name, left, array));
        }

        ImmutableArray<SqlTree> all = [.. comparisons];
        return all is [var only] ? only : Combine(name == "=" ? nameof(BoolExprType.OrExpr) : nameof(BoolExprType.AndExpr), all);
    }

    private static SqlTree Apply(string kind, string name, SqlTree? left, SqlTree? right)
    {
        // (a, b) = (1, 2) is a = 1 AND b = 2, and two rows are distinct when a column is.
        var isDistinct = kind == nameof(A_Expr_Kind.AexprDistinct);
        if ((isDistinct || (kind == nameof(A_Expr_Kind.AexprOp) && name is "=" or "<>")) && left is { Label: nameof(RowExpr), Children: [{ Label: "args", Children: var first }, ..] }
            && right is { Label: nameof(RowExpr), Children: [{ Label: "args", Children: var second }, ..] } && first.Length == second.Length)
        {
            return first.Length == 1 ? Apply(kind, name, first[0], second[0])
                : Combine(name == "=" && !isDistinct ? nameof(BoolExprType.AndExpr) : nameof(BoolExprType.OrExpr), first.Zip(second, (one, other) => Apply(kind, name, one, other)));
        }

        return new(kind, null, [new(Operator, name, []), .. left is null ? [] : new[] { left }, .. right is null ? [] : new[] { right }]);
    }

    private bool UsesColumn() => DeepRecursion.HasRoom ? Label == Column || (Label != nameof(SubLink) && Children.Any(child => child.UsesColumn())) : DeepRecursion.Run(UsesColumn);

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
