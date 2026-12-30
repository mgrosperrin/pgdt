using System.Collections.Immutable;
using System.Globalization;
using PGDT.Catalogs;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Comparison.Normalization;

/// <summary>The types that an expression starts from.</summary>
/// <param name="Columns">The type of each column that it can use, as PostgreSQL writes it.</param>
/// <param name="Result">The type that the expression is converted to, such as the one of the column that a default value is for.</param>
public sealed record ExpressionTypes(IReadOnlyDictionary<string, string> Columns, string? Result = null)
{
    /// <summary>
    /// The type that operators and functions see: the one under a domain, or the type itself. PostgreSQL converts a value
    /// of a domain before it does anything with it.
    /// </summary>
    public Func<string, string> BaseOf { get; init; } = type => type;

    /// <summary>
    /// The type of the bounds of a range that is not one of PostgreSQL, or the range of its multirange, and
    /// <see langword="null"/> for any other type.
    /// </summary>
    public Func<string, RangeContent?> RangeOf { get; init; } = _ => null;

    /// <summary>The attributes of a composite type, in order, with their types; nothing for any other type.</summary>
    public Func<string, ImmutableArray<(string Name, string Type)>> AttributesOf { get; init; } = _ => [];

    /// <summary>Whether a type is an enumeration: two of its values are the same when their texts are.</summary>
    public Func<string, bool> IsEnum { get; init; } = _ => false;

    /// <summary>The functions with a complete name that are not in <c>pg_catalog</c>.</summary>
    public Func<QualifiedName, ImmutableArray<CatalogRoutine>> RoutinesOf { get; init; } = _ => [];

    /// <summary>
    /// The same in the Source of a comparison, when it can have others: with one more function of the same name, the same
    /// call can mean this one.
    /// </summary>
    public Func<QualifiedName, ImmutableArray<CatalogRoutine>>? SourceRoutinesOf { get; init; }

    /// <summary>No column.</summary>
    public static ExpressionTypes None { get; } = new(ImmutableDictionary<string, string>.Empty);
}

/// <summary>What a range or a multirange has inside.</summary>
/// <param name="Element">The type of the bounds of a range, or the range of a multirange, as PostgreSQL writes it.</param>
/// <param name="IsMultirange">Whether it is a multirange.</param>
public sealed record RangeContent(string Element, bool IsMultirange);

/// <summary>
/// Removes the casts that PostgreSQL adds, or could have added. For each operator and function, it finds the types that
/// PostgreSQL chooses, writes them in the name, then removes the casts to these types from the operands. <c>m &gt; 5</c>
/// and <c>m &gt; (5)::numeric</c> both compare two numeric values, so they become the same, but <c>n / 2</c> and
/// <c>n::numeric / 2</c> do not use the same operator. When it is not certain of the types, it keeps the casts.
/// </summary>
internal sealed class AddedCasts(ExpressionTypes types)
{
    private const string Text = "text", Integer = "integer", Numeric = "numeric", Boolean = "boolean", Null = nameof(A_Const), AnyList = "\"any\"";

    // The conversions between the types that everybody uses are the same in every version.
    private static readonly CatalogPack Catalog = CatalogPacks.PostgreSql(PostgresSqlParser.GrammarVersion);

    private readonly Dictionary<SqlTree, string?> _types = new(ReferenceEqualityComparer.Instance);

    /// <summary>The tree without the casts that PostgreSQL adds.</summary>
    public SqlTree Remove(SqlTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);

        return types.Result is null ? Convert(tree, null) : Store(tree, types.Result);
    }

    /// <summary>An expression whose value goes in a column or in an attribute.</summary>
    private SqlTree Store(SqlTree tree, string type)
    {
        // The values get the type of the cast, which says more than the one of the column.
        if (tree.Label == SqlTree.Cast && IsArray(tree.Children[0]))
        {
            return Convert(tree, null);
        }

        // First to the length of the column, then to its type.
        foreach (var result in new[] { type, Base(type) }.Distinct())
        {
            tree = tree.Label == SqlTree.Cast && tree.Children[1].Value == result ? tree.Children[0] : tree;
        }

        return Convert(tree, Base(type));
    }

    /// <param name="tree">The tree.</param>
    /// <param name="target">The type to which PostgreSQL converts it, if this is certain.</param>
    private SqlTree Convert(SqlTree tree, string? target)
    {
        if (!DeepRecursion.HasRoom)
        {
            return ConvertElsewhere(tree, target);
        }

        if (tree.Label == SqlTree.Cast)
        {
            var (value, type) = (tree.Children[0], tree.Children[1].Value!);

            // ARRAY['a']::text[] is ARRAY['a'::text].
            if (IsArray(value) && ElementOf(type) is { } element && element == Base(element) && value.Children is [{ Children: var values } list])
            {
                var written = tree.Children[1];
                return Convert(value with { Children = [list with { Children = [.. values.Select(item => tree with { Children = [item, IsArray(item) ? written : written with { Value = element }] })] }] }, null);
            }

            // To the type under a domain, then to the domain.
            var under = types.BaseOf(type);
            if (type == target && value.Label == SqlTree.Cast && value.Children[1].Value == Base(under) && value.Children[0].Label == SqlTree.Literal)
            {
                value = value.Children[0];
            }

            if (Exact(type) == target || type == WrittenType(value))
            {
                return value.Label == SqlTree.Cast ? Convert(value, null) : Convert(value, target ?? (value.Label == SqlTree.Literal ? type : null));
            }

            return tree with { Children = [Convert(value, under == type ? null : Base(under)), tree.Children[1]] };
        }

        // What is between quotes only means something with its type.
        if (tree.Label == SqlTree.Literal)
        {
            return target is null || types.IsEnum(target) ? tree : SqlTree.ConvertCast(tree, target);
        }

        if (IsArray(tree) && tree.Children is [{ Children: var items }])
        {
            return Array(items, CommonType(items) ?? (items.All(IsUntyped) ? Text : null));
        }

        // Each value of a row has the type of its attribute.
        if (tree.Label == nameof(RowExpr) && target is not null && types.AttributesOf(types.BaseOf(target)) is { IsEmpty: false } attributes && Under(tree, "args").Length <= attributes.Length)
        {
            return tree with { Children = [.. tree.Children.Select(child => child.Label != "args" ? child : child with { Children = [.. child.Children.Zip(attributes, (value, attribute) => Store(value, attribute.Type))] })] };
        }

        // data['a'] looks for a key of a jsonb.
        if (tree.Label == nameof(A_Indirection) && target is null && Under(tree, "arg") is [var whole] && TypeOf(whole) == "jsonb")
        {
            return tree with { Children = [.. tree.Children.Select(child => child.Label != "indirection" ? Convert(child, null) : child with { Children = [.. child.Children.Select(Key)] })] };

            SqlTree Key(SqlTree part) => part.Label != nameof(A_Indices) ? Convert(part, null)
                : part with { Children = [.. part.Children.Select(bound => bound.Label is "uidx" ? bound with { Children = [Convert(bound.Children[0], TypeOf(bound.Children[0]) == Untyped ? Text : null)] } : bound)] };
        }

        if (tree.Label == nameof(CollateClause))
        {
            return tree with { Children = [.. tree.Children.Select(child => child.Label == "arg" ? child with { Children = [.. child.Children.Select(item => Convert(item, target))] } : child)] };
        }

        switch (tree.Children)
        {
            case [{ Label: SqlTree.Operator, Value: { } symbol } name, .. var operands]:
                return Operator(tree, name, symbol, operands);

            case [{ Label: SqlTree.Name, Value: { } function } name, { Label: "args" } arguments, .. var others] when tree.Label == nameof(FuncCall):
                if (RangeOf(function) is { IsMultirange: true } && arguments.Children is [var list] && IsArray(list) && others.Any(IsVariadic))
                {
                    // The ranges, as nearly everybody writes them.
                    return Convert(tree with { Children = [name, arguments with { Children = list.Children[0].Children }, .. others.Where(child => !IsVariadic(child))] }, target);
                }

                if (others.Any(child => child.Label == "agg_within_group") && others.FirstOrDefault(child => child.Label == "agg_order") is { } order)
                {
                    return OrderedSet(tree, name, function, arguments.Children, order);
                }

                var isVariadic = others.Any(IsVariadic);
                var found = SignatureOfRange(function, [.. arguments.Children.Select(TypeOf)]) is null ? FindFunction(function, arguments.Children, isVariadic) : null;
                if (isVariadic && found is { Routine: var called } && Display(called.CallArguments.Last().Type) != AnyList && ItemsOf(arguments.Children[^1]) is { IsEmpty: false } listed)
                {
                    // The values, as nearly everybody writes them.
                    return Convert(tree with { Children = [name, arguments with { Children = [.. arguments.Children[..^1], .. listed] }, .. others.Where(child => !IsVariadic(child))] }, target);
                }

                var signature = SignatureOfRange(function, [.. arguments.Children.Select(TypeOf)]) ?? found?.Signature;
                var targets = TargetsOf(signature, arguments.Children);
                return tree with
                {
                    Children =
                    [
                        Typed(name, targets), arguments with { Children = [.. arguments.Children.Select((item, index) => ConvertArgument(item, argument => targets.IsEmpty ? Convert(WithoutText(argument), null) : Convert(argument, targets[index])))] },
                        .. others.Select(child => Convert(child, null)),
                    ],
                };
        }

        // CASE a WHEN b compares a with b, and PostgreSQL does not show what it does to a.
        if (tree.Label == nameof(CaseExpr) && Under(tree, "arg") is [var compared])
        {
            tree = tree with
            {
                Children = [.. tree.Children.Select(child => child.Label != "args" ? child : child with { Children = [.. child.Children.Select(when => when with { Children = [.. when.Children.Select(WithType)] })] })],
            };

            SqlTree WithType(SqlTree part) => part.Label == "expr" && part.Children is [var value]
                && TargetsOf(FindOperator("=", [TypeOf(compared), TypeOf(value)]), [compared, value]) is [_, { } type] ? part with { Children = [Convert(value, type)] } : part;
        }

        // a IN (SELECT b ...) compares each b with a.
        if (tree.Label == nameof(SubLink) && Under(tree, "testexpr") is [var tested] && tested.Label != nameof(RowExpr) && OutputOf(tree) is { } output)
        {
            var symbol = Under(tree, "oper_name") is [.., { Children: [{ Value: { } written }] }] ? written : "=";
            if (TargetsOf(FindOperator(symbol, [TypeOf(tested), TypeOf(output)]), [tested, output]) is [{ } type, _])
            {
                return tree with { Children = [.. tree.Children.Select(child => child.Label == "testexpr" ? child with { Children = [Convert(tested, type)] } : Convert(child, null))] };
            }
        }

        // The results of COALESCE, GREATEST and CASE have one type.
        if (Results(tree) is { } results && TypeOf(tree) is { } common)
        {
            var inside = results.ToHashSet<SqlTree>(ReferenceEqualityComparer.Instance);
            return With(tree, child => Convert(child, inside.Contains(child) ? common : null)) with { Value = common };
        }

        return tree with { Children = [.. tree.Children.Select(child => Convert(child, null))] };
    }

    /// <summary>The arguments of <c>percentile_cont(0.5) WITHIN GROUP (ORDER BY a)</c> are both what is before and what is inside.</summary>
    private SqlTree OrderedSet(SqlTree tree, SqlTree name, string function, ImmutableArray<SqlTree> before, SqlTree order)
    {
        ImmutableArray<SqlTree> all = [.. before, .. order.Children.SelectMany(sort => Under(sort, "node"))];
        var targets = TargetsOf(FindFunction(function, all, isVariadic: false)?.Signature, all);
        var place = before.Length;
        return tree with
        {
            Children =
            [
                Typed(name, targets),
                .. tree.Children.Skip(1).Select(child => child.Label switch
                {
                    "args" => child with { Children = [.. before.Select((item, index) => Convert(item, Target(index)))] },
                    "agg_order" => child with { Children = [.. child.Children.Select(sort => sort with { Children = [.. sort.Children.Select(part => part.Label == "node" ? part with { Children = [Convert(part.Children[0], Target(place++))] } : part)] })] },
                    _ => Convert(child, null),
                }),
            ],
        };

        string? Target(int index) => targets.IsEmpty ? null : targets[index];
    }

    /// <summary>In <c>f(a =&gt; 1)</c>, only the value.</summary>
    private static SqlTree ConvertArgument(SqlTree argument, Func<SqlTree, SqlTree> convert) => argument.Label != nameof(NamedArgExpr) ? convert(argument)
        : argument with { Children = [.. argument.Children.Select(child => child.Label == "arg" ? child with { Children = [.. child.Children.Select(convert)] } : child)] };

    /// <summary>The values of a list that is written with them; nothing for another expression.</summary>
    private static ImmutableArray<SqlTree> ItemsOf(SqlTree list) =>
        IsArray(list) ? [.. list.Children.SelectMany(child => child.Children)]
        : list.Label == SqlTree.Cast && IsArray(list.Children[0]) && ElementOf(list.Children[1].Value!) is { } element ? [.. ItemsOf(list.Children[0]).Select(item => list with { Children = [item, list.Children[1] with { Value = element }] })]
        : [];

    // Apart, so that the usual case does not create a delegate.
    private SqlTree ConvertElsewhere(SqlTree tree, string? target) => DeepRecursion.Run(() => Convert(tree, target));

    private SqlTree Operator(SqlTree tree, SqlTree name, string symbol, ImmutableArray<SqlTree> operands)
    {
        // The values of a list have one type, with what IN looks for, and = ANY compares each one.
        if (operands is [var left, var list] && tree.Label is nameof(A_Expr_Kind.AexprOpAny) or nameof(A_Expr_Kind.AexprOpAll))
        {
            var (values, converted) = list.Label == SqlTree.Cast && IsArray(list.Children[0]) ? (list.Children[0], ElementOf(list.Children[1].Value!)) : (list, null);
            if (!IsArray(values) || values.Children is not [{ Children: var items }])
            {
                // Each item is compared as a value of the type under its domain.
                var content = TypeOf(list) switch { Untyped => TypeOf(left), { } array => ElementOf(array), _ => null };
                var chosen = content is null or Untyped ? [] : TargetsOf(FindOperator(symbol, [TypeOf(left), content]), [left, list]);
                return chosen is [{ } first, { } second]
                    ? tree with { Children = [Typed(name, chosen), Convert(left, first), Convert(list, second + "[]")] }
                    : With(tree, child => Convert(child, null));
            }

            // PostgreSQL reads its own (ARRAY['a'::varchar])::text[] as ARRAY[('a'::varchar)::text].
            if (converted is null && items is [{ Label: SqlTree.Cast, Children: [{ Label: SqlTree.Cast }, { Value: { } outer }] }, ..]
                && items.All(item => item.Label == SqlTree.Cast && item.Children[1].Value == outer && item.Children[0].Label == SqlTree.Cast && item.Children[0].Children[1].Value == items[0].Children[0].Children[1].Value))
            {
                (list, converted, items) = (items[0], outer, [.. items.Select(item => item.Children[0])]);
                values = values with { Children = [values.Children[0] with { Children = items }] };
            }

            // A conversion that PostgreSQL would not make by itself can change the values: ARRAY[1.5]::integer[].
            if (converted is not null && CommonType(items) is { } given && given != converted && !IsImplicit(given, converted))
            {
                var written = list.Children[1] with { Value = converted };
                items = [.. items.Select(item => list with { Children = [item, written] })];
                values = values with { Children = [values.Children[0] with { Children = items }] };
            }

            var isIn = converted is null && (values.Label == SqlTree.InList || items.All(item => item.Label == SqlTree.Integer));
            var element = CommonType(isIn ? items.Insert(0, left) : items) ?? (items.All(IsUntyped) ? converted ?? Text : null);
            var signature = element is null ? null : FindOperator(symbol, [TypeOf(left), converted ?? element]);
            var found = TargetsOf(signature, [left, values]);
            return found.IsEmpty
                ? With(tree, child => Convert(child, null))
                : tree with { Children = [Typed(name, found), Convert(left, found[0]), Array(items, element)] };
        }

        var targets = TargetsOf(FindOperator(symbol, [.. operands.Select(TypeOf)]), operands);
        if (!targets.IsEmpty && targets.All(target => target is not null && !IsBuiltIn(target)))
        {
            // The one of the type, wherever it is.
            name = name with { Value = symbol[(symbol.LastIndexOf('.') + 1)..] };
        }

        return tree with { Children = [Typed(name, targets), .. operands.Select((operand, index) => targets.IsEmpty ? Convert(WithoutSame(operand, index), null) : Convert(operand, targets[index]))] };

        // For an operator that is not known here, a text between quotes gets the type of the other operand.
        SqlTree WithoutSame(SqlTree operand, int index) => operands.Length == 2 && operand.Label == SqlTree.Cast && operand.Children[0].Label == SqlTree.Literal
            && operand.Children[1].Value == TypeOf(operands[1 - index]) ? operand.Children[0] : operand;
    }

    /// <summary>The types to which PostgreSQL converts operands or arguments.</summary>
    private ImmutableArray<string?> TargetsOf(ImmutableArray<string>? signature, ImmutableArray<SqlTree> operands)
    {
        return signature is { } found ? [.. found.Select(type => Actual(type, found, [.. operands.Select(TypeOf)]))] : [];
    }

    /// <summary>The type that a parameter or a result has for these operands, or <see langword="null"/> when it is not certain.</summary>
    private string? Actual(string type, ImmutableArray<string> signature, ImmutableArray<string?> operands)
    {
        // The same name, such as anyarray, is the same type everywhere.
        return Certain(type) ?? Given(type) ?? type switch
        {
            "anyelement" => ContentOf(Given("anyrange") ?? ContentOf(Given("anymultirange"))) ?? ElementOf(Given("anyarray")),
            "anyarray" => (Given("anyelement") ?? Given("anynonarray")) is { } item ? item + "[]" : null,
            "anycompatible" => ElementOf(Given("anycompatiblearray")) ?? Common(),
            "anyrange" => ContentOf(Given("anymultirange")),
            _ => null,
        };

        string? Given(string any) => operands.Where((_, index) => signature[index] == any).Where(operand => operand != Untyped).Distinct().ToList() is [{ } only] ? only : null;

        // Not one type for all, but one that all can become.
        string? Common()
        {
            string? found = null;
            foreach (var operand in operands.Where((_, index) => signature[index] == type).Where(operand => operand != Untyped))
            {
                found = operand is null ? null
                    : found is null || found == operand || (IsImplicit(found, operand) && !IsImplicit(operand, found)) ? operand
                    : IsImplicit(operand, found) ? found
                    : null;
                if (found is null)
                {
                    return null;
                }
            }

            return found;
        }

        string? ContentOf(string? range) => range is null ? null : RangeOf(range)?.Element;
    }

    private RangeContent? RangeOf(string type) => types.RangeOf(type)
        ?? (NameOf(type) is { } name && Catalog.FindTypes(name).Items is [{ Kind: CatalogTypeKind.Range or CatalogTypeKind.Multirange, Element: { } element } found]
            ? new(Display(element), found.Kind == CatalogTypeKind.Multirange) : null);

    /// <summary>A range type comes with functions that have its name, and take its bounds.</summary>
    private ImmutableArray<string>? SignatureOfRange(string function, ImmutableArray<string?> arguments) => types.RangeOf(function) switch
    {
        { IsMultirange: false } range when arguments.Length is 2 => [range.Element, range.Element],
        { IsMultirange: false } range when arguments.Length is 3 => [range.Element, range.Element, Text],
        { IsMultirange: true } multirange => [.. arguments.Select(argument => ElementOf(argument) is null ? multirange.Element : multirange.Element + "[]")],
        _ => null,
    };

    /// <summary>A list of values: the type of the numbers in it changes nothing.</summary>
    private SqlTree Array(ImmutableArray<SqlTree> items, string? element)
    {
        ImmutableArray<SqlTree> values = [.. items.Select(item => Convert(item, element))];
        return new(nameof(A_ArrayExpr), values.All(item => item.Label == SqlTree.Integer) ? null : element, [new("elements", null, values)]);
    }

    private static SqlTree With(SqlTree tree, Func<SqlTree, SqlTree> convert) => tree with
    {
        Children = [.. tree.Children.Select(child => child.Label is "args" or "elements" or "defresult" or "result" or nameof(CaseWhen) ? With(child, convert) : convert(child))],
    };

    private static SqlTree Typed(SqlTree name, ImmutableArray<string?> signature) => signature.IsEmpty ? name : name with { Value = $"{name.Value}({string.Join(',', signature)})" };

    private static bool IsVariadic(SqlTree tree) => tree.Label == "func_variadic";

    private static bool IsArray(SqlTree tree) => tree.Label is SqlTree.InList or nameof(A_ArrayExpr);

    /// <summary>A text between quotes, or NULL: its type comes from where it is.</summary>
    private static bool IsUntyped(SqlTree tree) => tree.Label is SqlTree.Literal or Null;

    /// <summary>
    /// For a function that is not known here, such as one of the project: PostgreSQL makes a text of what is between
    /// quotes, if there is a version of the function for it.
    /// </summary>
    private static SqlTree WithoutText(SqlTree argument) =>
        argument.Label == SqlTree.Cast && argument.Children[1].Value == Text && argument.Children[0].Label == SqlTree.Literal ? argument.Children[0] : argument;

    /// <summary>What gives the result of a node, when its type is the one that they have in common.</summary>
    private static ImmutableArray<SqlTree>? Results(SqlTree tree) => tree.Label switch
    {
        nameof(CoalesceExpr) or nameof(MinMaxExpr) => Under(tree, "args"),
        nameof(CaseExpr) => [.. Under(tree, "args").SelectMany(when => Under(when, "result")), .. Under(tree, "defresult")],
        _ => null,
    };

    /// <summary>The only column of a query inside an expression.</summary>
    private static SqlTree? OutputOf(SqlTree link) => Under(link, "subselect") is [{ Label: nameof(SelectStmt) } query] && Under(query, "target_list") is [{ Label: nameof(ResTarget) } target]
        && Under(target, "val") is [var value] ? value : null;

    private static ImmutableArray<SqlTree> Under(SqlTree tree, string field) => [.. tree.Children.Where(child => child.Label == field).SelectMany(child => child.Children)];

    /// <summary>The type of an expression, without its length, or <see langword="null"/> when it is not certain.</summary>
    public string? TypeOf(SqlTree tree) => WrittenType(tree) is { } type ? BaseType(type) : null;

    /// <summary>The type under a domain, also for the items of an array.</summary>
    private string BaseType(string type) => Base(types.BaseOf(type)) is var found && ElementOf(found) is { } item ? Base(types.BaseOf(item)) + "[]" : found;

    private string? WrittenType(SqlTree tree)
    {
        if (!DeepRecursion.HasRoom)
        {
            return WrittenTypeElsewhere(tree);
        }

        if (!_types.TryGetValue(tree, out var type))
        {
            _types.Add(tree, type = FindType(tree));
        }

        return type;
    }

    private string? WrittenTypeElsewhere(SqlTree tree) => DeepRecursion.Run(() => WrittenType(tree));

    private string? FindType(SqlTree tree)
    {
        switch (tree.Label)
        {
            case SqlTree.Cast:
                return tree.Children[1].Value;
            case SqlTree.Literal or Null:
                return Untyped;
            case SqlTree.Integer:
                return Integer;
            case SqlTree.Decimal:
                return long.TryParse(tree.Value, CultureInfo.InvariantCulture, out _) ? "bigint" : Numeric;
            case SqlTree.Boolean or nameof(BoolExprType.AndExpr) or nameof(BoolExprType.OrExpr) or nameof(BoolExpr) or nameof(NullTest) or nameof(BooleanTest):
                return Boolean;
            case nameof(SQLValueFunction):
                return tree.Children.FirstOrDefault(child => child.Label == "op")?.Value switch
                {
                    nameof(SQLValueFunctionOp.SvfopCurrentDate) => "date",
                    nameof(SQLValueFunctionOp.SvfopCurrentTime) or nameof(SQLValueFunctionOp.SvfopCurrentTimeN) => "time with time zone",
                    nameof(SQLValueFunctionOp.SvfopCurrentTimestamp) or nameof(SQLValueFunctionOp.SvfopCurrentTimestampN) => "timestamp with time zone",
                    nameof(SQLValueFunctionOp.SvfopLocaltime) or nameof(SQLValueFunctionOp.SvfopLocaltimeN) => "time without time zone",
                    nameof(SQLValueFunctionOp.SvfopLocaltimestamp) or nameof(SQLValueFunctionOp.SvfopLocaltimestampN) => "timestamp without time zone",
                    nameof(SQLValueFunctionOp.SvfopCurrentRole) or nameof(SQLValueFunctionOp.SvfopCurrentUser) or nameof(SQLValueFunctionOp.SvfopUser) or nameof(SQLValueFunctionOp.SvfopSessionUser)
                        or nameof(SQLValueFunctionOp.SvfopCurrentCatalog) or nameof(SQLValueFunctionOp.SvfopCurrentSchema) => "name",
                    _ => null,
                };
            case SqlTree.Column:
                return QualifiedName.TryParse(tree.Value!, out var column) ? types.Columns.GetValueOrDefault(column.Name) : null;
            case nameof(SubLink):
                return tree.Children.FirstOrDefault(child => child.Label == "sub_link_type")?.Value switch
                {
                    nameof(SubLinkType.ExprSublink) => OutputOf(tree) is { } output ? TypeOf(output) is var type && type == Untyped ? Text : type : null,
                    nameof(SubLinkType.ArraySublink) => OutputOf(tree) is { } item && TypeOf(item) is { } inner ? (inner == Untyped ? Text : inner) + "[]" : null,
                    _ => Boolean,
                };
            case nameof(CollateClause):
                return Under(tree, "arg") is [var collated] ? TypeOf(collated) : null;
            case nameof(A_Indirection):
                return Under(tree, "arg") is [var whole] && TypeOf(whole) is { } outer ? Inside(outer, Under(tree, "indirection")) : null;
            case SqlTree.InList or nameof(A_ArrayExpr):
                return tree.Children is [{ Children: var items }] && (CommonType(items) ?? (items.All(IsUntyped) ? Text : null)) is { } element ? element + "[]" : null;
            case nameof(FuncCall) when tree.Children is [{ Value: { } name }, ..]:
                var arguments = Under(tree, "args");
                ImmutableArray<string?> given = [.. arguments.Select(TypeOf)];
                return SignatureOfRange(name, given) is not null ? name
                    : FindFunction(name, arguments, tree.Children.Any(IsVariadic)) is { Routine.Returns: { } returned } found ? Actual(Display(returned), found.Signature, given)
                    : null;
            case nameof(NamedArgExpr):
                return Under(tree, "arg") is [var value] ? TypeOf(value) : null;
        }

        if (Results(tree) is { } results)
        {
            return CommonType(results) ?? (results.All(IsUntyped) ? Text : null);
        }

        return tree.Children is not [{ Label: SqlTree.Operator, Value: { } symbol }, .. var operands] ? null
            : tree.Label == nameof(A_Expr_Kind.AexprNullif) ? TypeOf(operands[0])
            : tree.Label != nameof(A_Expr_Kind.AexprOp) ? Boolean
            : FindOperator(symbol, [.. operands.Select(TypeOf)]) is { } signature ? OperatorsOf(symbol, signature.Length).Where(item => SignatureOf(item).SequenceEqual(signature))
                .Select(item => Actual(Display(item.Result), signature, [.. operands.Select(TypeOf)])).FirstOrDefault()
            : null;
    }

    /// <summary>The type of <c>[1]</c> or <c>.name</c> after a value. An array with several dimensions has the same type as with one.</summary>
    private string? Inside(string type, ImmutableArray<SqlTree> path)
    {
        string? inside = type;
        for (var place = 0; place < path.Length && inside is not null; place++)
        {
            if (path[place].Label != nameof(A_Indices))
            {
                inside = path[place] is { Label: "String", Children: [{ Value: { } name }] } ? types.AttributesOf(Base(types.BaseOf(inside))).FirstOrDefault(attribute => attribute.Name == name).Type : null;
            }
            else if (place == path.Length - 1 || path[place + 1].Label != nameof(A_Indices))
            {
                inside = path[place].Children.Any(child => child.Label == "is_slice") ? null : ElementOf(Base(types.BaseOf(inside)));
            }
        }

        return inside;
    }

    private const string Untyped = "unknown";

    /// <summary>The type to which PostgreSQL converts values that must have the same one.</summary>
    /// <returns><see langword="null"/> when it is not certain, or when none has a type.</returns>
    private string? CommonType(ImmutableArray<SqlTree> items)
    {
        string? found = null;
        foreach (var type in items.Select(TypeOf))
        {
            if (type is null)
            {
                return null;
            }

            // The first one stays, unless another one is wider.
            found = type == Untyped || type == found ? found
                : found is null || (IsImplicit(found, type) && !IsImplicit(type, found)) ? type
                : IsImplicit(type, found) ? found
                : null;
            if (found is null && type != Untyped)
            {
                return null;
            }
        }

        return found;
    }

    /// <summary>The types of the operands of the operator that PostgreSQL chooses.</summary>
    private ImmutableArray<string>? FindOperator(string symbol, ImmutableArray<string?> operands)
    {
        // A text between quotes gets the type of the other operand.
        ImmutableArray<string?> written = operands switch
        {
            [Untyped, { } right] => [right, right],
            [{ } left, Untyped] => [left, left],
            _ => operands,
        };

        // An enumeration, or a type of an extension, has its own operators to compare.
        if (written is [{ } first, var second] && first == second && (symbol is "=" or "<>" or "<" or "<=" or ">" or ">=" || symbol.Contains('.', StringComparison.Ordinal)) && ElementOf(first) is null && !IsBuiltIn(first))
        {
            return [first, first];
        }

        var candidates = OperatorsOf(symbol, operands.Length).Select(SignatureOf).ToList();
        return candidates.Find(candidate => candidate.AsEnumerable<string?>().SequenceEqual(written)) is { IsDefault: false } exact ? exact : Choose(candidates, operands);
    }

    /// <summary>The function that PostgreSQL chooses for a call, with the type of the parameter of each argument.</summary>
    private (CatalogRoutine Routine, ImmutableArray<string> Signature)? FindFunction(string name, ImmutableArray<SqlTree> arguments, bool isVariadic)
    {
        if (!QualifiedName.TryParse(name, out var parsed))
        {
            return null;
        }

        // Someone can have made a function with the same name, but the search path always starts with pg_catalog.
        ImmutableArray<string?> names = [.. arguments.Select(argument => argument.Label == nameof(NamedArgExpr) ? argument.Children.FirstOrDefault(child => child.Label == "name")?.Value : null)];
        var candidates = (parsed.Parts.Length == 1 ? Catalog.FindRoutines(new(CatalogPack.SystemSchema, parsed.Name)).Items : types.RoutinesOf(parsed))
            .Select(routine => (Routine: routine, Signature: SignatureOf(routine, names, isVariadic))).Where(candidate => !candidate.Signature.IsDefault)
            .OrderBy(candidate => candidate.Routine.CallArguments.Count()).ToList();
        ImmutableArray<string?> given = [.. arguments.Select(TypeOf)];

        // With only one, the types can change nothing.
        return candidates is [var only] && given.Contains(null) ? only
            : Choose([.. candidates.Select(candidate => candidate.Signature)], given) is { } chosen ? candidates.Find(candidate => candidate.Signature.SequenceEqual(chosen))
            : null;
    }

    /// <summary>The types of the parameters for the arguments of a call, or the default value when the function cannot have them.</summary>
    /// <param name="routine">The function.</param>
    /// <param name="names">The name that each argument has in the call, if any.</param>
    /// <param name="isVariadic">Whether the last argument is after <c>VARIADIC</c>.</param>
    private static ImmutableArray<string> SignatureOf(CatalogRoutine routine, ImmutableArray<string?> names, bool isVariadic)
    {
        ImmutableArray<CatalogArgument> parameters = [.. routine.CallArguments];
        var hasList = parameters is [.., { Mode: CatalogArgumentMode.Variadic }];
        if (hasList && !isVariadic)
        {
            // Each value of the list is an argument.
            var item = Display(parameters[^1].Type) switch { "anyarray" => "anyelement", "anycompatiblearray" => "anycompatible", var list => ElementOf(list) ?? list };
            return names.Length < parameters.Length || names.Any(name => name is not null) ? default
                : [.. parameters[..^1].Select(parameter => Display(parameter.Type)), .. Enumerable.Repeat(item, names.Length - parameters.Length + 1)];
        }

        if (names.Length > parameters.Length || isVariadic != hasList)
        {
            return default;
        }

        ImmutableArray<int> places = [.. names.Select((name, place) => name is null ? place : parameters.ToList().FindIndex(parameter => parameter.Name == name))];
        return places.Contains(-1) || places.Distinct().Count() < places.Length || Enumerable.Range(0, parameters.Length - routine.DefaultCount).Except(places).Any() ? default
            : [.. places.Select(place => Display(parameters[place].Type))];
    }

    /// <summary>
    /// The rules of PostgreSQL to choose between operators or functions with the same name, up to the point where they
    /// need more than the types: see "Operator Type Resolution" in its documentation.
    /// </summary>
    private ImmutableArray<string>? Choose(List<ImmutableArray<string>> candidates, ImmutableArray<string?> written)
    {
        if (written.Contains(null))
        {
            return null;
        }

        var possible = candidates.FindAll(Accepts);
        possible = Best(possible, candidate => candidate.Zip(written).Count(pair => pair.First == pair.Second));
        possible = Best(possible, candidate => candidate.Zip(written).Count(pair => pair.Second != Untyped && (pair.First == pair.Second || IsPreferred(pair.First))));

        // A text between quotes is a text when it can be.
        possible = Best(possible, candidate => candidate.Zip(written).Count(pair => pair.Second == Untyped && IsText(pair.First)));
        possible = Best(possible, candidate => candidate.Zip(written).Count(pair => pair.Second == Untyped && IsPreferred(pair.First)));
        return possible is [var only] ? only : null;

        bool Accepts(ImmutableArray<string> candidate) =>
            candidate.Select(type => Certain(type) is null ? type : BaseType(type)).Zip(written)
                .All(pair => pair.Second == Untyped || pair.First == pair.Second || (Certain(pair.First) is null ? CanStandFor(pair.First, pair.Second!) : IsImplicit(pair.Second!, pair.First)));

        static List<ImmutableArray<string>> Best(List<ImmutableArray<string>> found, Func<ImmutableArray<string>, int> count) =>
            found.Count == 0 ? found : [.. found.GroupBy(count).MaxBy(group => group.Key)!];
    }

    private static IEnumerable<CatalogOperator> OperatorsOf(string symbol, int count) =>
        Catalog.FindOperators(new(CatalogPack.SystemSchema, symbol)).Items.Where(item => (item.Left is null) == (count == 1));

    private static ImmutableArray<string> SignatureOf(CatalogOperator item) =>
        item.Left is null ? [Display(item.Right)] : [Display(item.Left), Display(item.Right)];

    /// <summary>The name of a type in a cast. An array has a name in the catalog that nobody writes: _text.</summary>
    private static string Display(QualifiedName type) =>
        !type.Name.StartsWith('_') ? SqlTypeNames.ToDisplay(type)
            : Catalog.FindTypes(type).Items is [{ Category: 'A', Element: { } element }] ? SqlTypeNames.ToDisplay(element) + "[]"
            : type.Parts is [not CatalogPack.SystemSchema, { Length: > 1 } array] ? SqlTypeNames.ToDisplay(type.Qualifier!.Append(array[1..])) + "[]"
            : SqlTypeNames.ToDisplay(type);

    /// <summary>The type, unless it stands for others.</summary>
    private static string? Certain(string type) => type.StartsWith("any", StringComparison.Ordinal) || type.StartsWith("\"any", StringComparison.Ordinal) ? null : type;

    private bool CanStandFor(string any, string type) =>
        any == "anynonarray" ? ElementOf(type) is null
        : any.EndsWith("array", StringComparison.Ordinal) ? type.EndsWith("[]", StringComparison.Ordinal)
        : any.EndsWith("multirange", StringComparison.Ordinal) ? RangeOf(type) is { IsMultirange: true }
        : any.EndsWith("range", StringComparison.Ordinal) ? RangeOf(type) is { IsMultirange: false }
        : any.EndsWith("enum", StringComparison.Ordinal) ? !IsBuiltIn(type) && RangeOf(type) is null && ElementOf(type) is null
        : true;

    private static bool IsBuiltIn(string type) => ElementOf(type) is { } element ? IsBuiltIn(element) : NameOf(type) is { } name && Catalog.FindTypes(name).IsFound;

    private static bool IsPreferred(string type) => NameOf(type) is { } name && Catalog.FindTypes(name).Items is [{ IsPreferred: true }];

    private static bool IsText(string type) => NameOf(type) is { } name && Catalog.FindTypes(name).Items is [{ Category: 'S' }];

    private static bool IsImplicit(string from, string to) => NameOf(from) is { } source && NameOf(to) is { } target
        && Catalog.FindCasts(source, target).Items.Any(cast => cast.Context == CatalogCastContext.Implicit);

    private static QualifiedName? NameOf(string type) => SqlTypeNames.FromSql(type)
        ?? (QualifiedName.TryParse(type, out var name) ? name.Parts.Length == 1 ? new(CatalogPack.SystemSchema, name.Name) : name : null);

    private static string? ElementOf(string? array) => array?.EndsWith("[]", StringComparison.Ordinal) == true ? array[..^2] : null;

    /// <summary>A type without its length: <c>timestamp(3) without time zone</c> is <c>timestamp without time zone</c>.</summary>
    private static string Base(string type)
    {
        var start = type.IndexOf('(', StringComparison.Ordinal);
        var end = type.IndexOf(')', StringComparison.Ordinal);
        return start < 0 || end < start ? Exact(type) : type.Remove(start, end - start + 1);
    }

    /// <summary>character alone is character(1): the type without a length has another name in casts.</summary>
    private static string Exact(string type) => type == "bpchar" ? "character" : type;
}
