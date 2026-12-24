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
    /// <summary>No column.</summary>
    public static ExpressionTypes None { get; } = new(ImmutableDictionary<string, string>.Empty);
}

/// <summary>
/// Removes the casts that PostgreSQL adds, or could have added. For each operator and function, it finds the types that
/// PostgreSQL chooses, writes them in the name, then removes the casts to these types from the operands. <c>m &gt; 5</c>
/// and <c>m &gt; (5)::numeric</c> both compare two numeric values, so they become the same, but <c>n / 2</c> and
/// <c>n::numeric / 2</c> do not use the same operator. When it is not certain of the types, it keeps the casts.
/// </summary>
internal sealed class AddedCasts(ExpressionTypes types)
{
    private const string Text = "text", Integer = "integer", Numeric = "numeric", Boolean = "boolean", Null = nameof(A_Const);

    // The conversions between the types that everybody uses are the same in every version.
    private static readonly CatalogPack Catalog = CatalogPacks.PostgreSql(PostgresSqlParser.GrammarVersion);

    private readonly Dictionary<SqlTree, string?> _types = new(ReferenceEqualityComparer.Instance);

    /// <summary>The tree without the casts that PostgreSQL adds.</summary>
    public SqlTree Remove(SqlTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);

        // First to the length of the column, then to its type.
        foreach (var result in types.Result is { } type ? new[] { type, Base(type) }.Distinct() : [])
        {
            tree = tree.Label == SqlTree.Cast && tree.Children[1].Value == result ? tree.Children[0] : tree;
        }

        return Convert(tree, types.Result is null ? null : Base(types.Result));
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
            if (Exact(type) == target || type == WrittenType(value))
            {
                return value.Label == SqlTree.Cast ? Convert(value, null) : Convert(value, target ?? (value.Label == SqlTree.Literal ? type : null));
            }

            // ARRAY['a']::text[] is ARRAY['a'::text].
            return IsArray(value) && ElementOf(type) is { } element && element == Base(element) && value.Children is [{ Children: var values }] && values.All(IsUntyped)
                ? Array(values, element)
                : tree with { Children = [Convert(value, null), tree.Children[1]] };
        }

        // What is between quotes only means something with its type.
        if (tree.Label == SqlTree.Literal)
        {
            return target is null ? tree : SqlTree.ConvertCast(tree, target);
        }

        if (IsArray(tree) && tree.Children is [{ Children: var items }])
        {
            return Array(items, CommonType(items) ?? (items.All(IsUntyped) ? Text : null));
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
                var signature = FindFunction(function, [.. arguments.Children.Select(TypeOf)])?.CallArguments.Select(argument => Display(argument.Type)).ToImmutableArray();
                var targets = TargetsOf(signature, arguments.Children);
                return tree with
                {
                    Children =
                    [
                        Typed(name, targets), arguments with { Children = [.. arguments.Children.Select((item, index) => targets.IsEmpty ? Convert(WithoutText(item), null) : Convert(item, targets[index]))] },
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

        // The results of COALESCE, GREATEST and CASE have one type.
        if (Results(tree) is { } results && TypeOf(tree) is { } common)
        {
            var inside = results.ToHashSet<SqlTree>(ReferenceEqualityComparer.Instance);
            return With(tree, child => Convert(child, inside.Contains(child) ? common : null)) with { Value = common };
        }

        return tree with { Children = [.. tree.Children.Select(child => Convert(child, null))] };
    }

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
                return With(tree, child => Convert(child, null));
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

        return tree with { Children = [Typed(name, targets), .. operands.Select((operand, index) => Convert(operand, targets.IsEmpty ? null : targets[index]))] };
    }

    /// <summary>The types to which PostgreSQL converts operands or arguments.</summary>
    private ImmutableArray<string?> TargetsOf(ImmutableArray<string>? signature, ImmutableArray<SqlTree> operands)
    {
        return signature is { } found ? [.. found.Select(type => Certain(type) ?? Actual(found, type))] : [];

        // The same name, such as anyarray, is the same type everywhere.
        string? Actual(ImmutableArray<string> signature, string any) =>
            operands.Where((_, index) => signature[index] == any).Select(TypeOf).Where(type => type != Untyped).Distinct().ToList() is [{ } only] ? only : null;
    }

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

    private static ImmutableArray<SqlTree> Under(SqlTree tree, string field) => [.. tree.Children.Where(child => child.Label == field).SelectMany(child => child.Children)];

    /// <summary>The type of an expression, without its length, or <see langword="null"/> when it is not certain.</summary>
    private string? TypeOf(SqlTree tree) => WrittenType(tree) is { } type ? Base(type) : null;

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
            case SqlTree.Column:
                return QualifiedName.TryParse(tree.Value!, out var column) ? types.Columns.GetValueOrDefault(column.Name) : null;
            case nameof(CollateClause):
                return Under(tree, "arg") is [var collated] ? TypeOf(collated) : null;
            case SqlTree.InList or nameof(A_ArrayExpr):
                return tree.Children is [{ Children: var items }] && (CommonType(items) ?? (items.All(IsUntyped) ? Text : null)) is { } element ? element + "[]" : null;
            case nameof(FuncCall) when tree.Children is [{ Value: { } name }, ..]:
                return FindFunction(name, [.. Under(tree, "args").Select(TypeOf)]) is { Returns: { } returned } ? Certain(Display(returned)) : null;
        }

        if (Results(tree) is { } results)
        {
            return CommonType(results) ?? (results.All(IsUntyped) ? Text : null);
        }

        return tree.Children is not [{ Label: SqlTree.Operator, Value: { } symbol }, .. var operands] ? null
            : tree.Label == nameof(A_Expr_Kind.AexprNullif) ? TypeOf(operands[0])
            : tree.Label != nameof(A_Expr_Kind.AexprOp) ? Boolean
            : FindOperator(symbol, [.. operands.Select(TypeOf)]) is { } signature ? OperatorsOf(symbol, signature.Length).Where(item => SignatureOf(item).SequenceEqual(signature)).Select(item => Certain(Display(item.Result))).FirstOrDefault()
            : null;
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
    private static ImmutableArray<string>? FindOperator(string symbol, ImmutableArray<string?> operands)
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

    private static CatalogRoutine? FindFunction(string name, ImmutableArray<string?> arguments)
    {
        // Someone can have made a function with the same name, but the search path always starts with pg_catalog.
        if (!QualifiedName.TryParse(name, out var parsed) || parsed.Parts.Length != 1)
        {
            return null;
        }

        var candidates = Catalog.FindRoutines(new(CatalogPack.SystemSchema, parsed.Name)).Items
            .Where(routine => routine.CallArguments.Count() == arguments.Length && routine.CallArguments.All(argument => argument.Mode != CatalogArgumentMode.Variadic))
            .Select(routine => (Routine: routine, Signature: routine.CallArguments.Select(argument => Display(argument.Type)).ToImmutableArray())).ToList();
        return Choose([.. candidates.Select(candidate => candidate.Signature)], arguments) is { } chosen ? candidates.Find(candidate => candidate.Signature.SequenceEqual(chosen)).Routine : null;
    }

    /// <summary>
    /// The rules of PostgreSQL to choose between operators or functions with the same name, up to the point where they
    /// need more than the types: see "Operator Type Resolution" in its documentation.
    /// </summary>
    private static ImmutableArray<string>? Choose(List<ImmutableArray<string>> candidates, ImmutableArray<string?> written)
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
            candidate.Zip(written).All(pair => pair.Second == Untyped || pair.First == pair.Second || (Certain(pair.First) is null ? CanStandFor(pair.First, pair.Second!) : IsImplicit(pair.Second!, pair.First)));

        static List<ImmutableArray<string>> Best(List<ImmutableArray<string>> found, Func<ImmutableArray<string>, int> count) =>
            found.Count == 0 ? found : [.. found.GroupBy(count).MaxBy(group => group.Key)!];
    }

    private static IEnumerable<CatalogOperator> OperatorsOf(string symbol, int count) =>
        Catalog.FindOperators(new(CatalogPack.SystemSchema, symbol)).Items.Where(item => (item.Left is null) == (count == 1));

    private static ImmutableArray<string> SignatureOf(CatalogOperator item) =>
        item.Left is null ? [Display(item.Right)] : [Display(item.Left), Display(item.Right)];

    /// <summary>The name of a type in a cast. An array has a name in the catalog that nobody writes: _text.</summary>
    private static string Display(QualifiedName type) =>
        type.Name.StartsWith('_') && Catalog.FindTypes(type).Items is [{ Category: 'A', Element: { } element }] ? SqlTypeNames.ToDisplay(element) + "[]" : SqlTypeNames.ToDisplay(type);

    /// <summary>The type, unless it stands for others.</summary>
    private static string? Certain(string type) => type.StartsWith("any", StringComparison.Ordinal) || type.StartsWith("\"any", StringComparison.Ordinal) ? null : type;

    private static bool CanStandFor(string any, string type) =>
        any == "anynonarray" ? ElementOf(type) is null
        : any.EndsWith("array", StringComparison.Ordinal) ? type.EndsWith("[]", StringComparison.Ordinal)
        : any.EndsWith("range", StringComparison.Ordinal) || any.EndsWith("enum", StringComparison.Ordinal) ? type.Contains("range", StringComparison.Ordinal) || !IsBuiltIn(type)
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
