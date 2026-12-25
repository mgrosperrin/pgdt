using System.Collections.Immutable;
using System.Globalization;
using PGDT.Catalogs;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Expressions;

/// <summary>
/// Chooses between the operators and the functions with the same name, as PostgreSQL does (<c>func_select_candidate</c>).
/// An extension can have some for its own types, which PGDT must write with their schema.
/// </summary>
/// <param name="catalog">What is known.</param>
/// <param name="searchPath">The search path of the scripts.</param>
/// <param name="typeOfColumn">The type of a column, as the script writes it.</param>
/// <param name="typeOfOther">The type of what only a query can tell, such as another query.</param>
internal sealed class CallTypes(ICatalog catalog, ImmutableArray<string> searchPath, Func<ColumnRef, string?> typeOfColumn, Func<Node, QualifiedName?>? typeOfOther = null)
{
    /// <summary>A text between quotes, or NULL: its type comes from where it is.</summary>
    public static readonly QualifiedName Untyped = InSystemSchema("unknown");

    private static readonly QualifiedName Boolean = InSystemSchema("bool"), Text = InSystemSchema("text");

    private readonly Dictionary<Node, QualifiedName?> _types = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether a type is not one of PostgreSQL.</summary>
    public static bool IsOwn(QualifiedName? type) => type is not null && type.Parts[0] != CatalogPack.SystemSchema;

    /// <summary>The type of an expression, or <see langword="null"/> when it is not certain.</summary>
    public QualifiedName? TypeOf(Node? node)
    {
        if (node is null)
        {
            return null;
        }

        if (!DeepRecursion.HasRoom)
        {
            return TypeOfElsewhere(node);
        }

        if (!_types.TryGetValue(node, out var type))
        {
            _types[node] = type = FindType(node);
        }

        return type;
    }

    /// <summary>The operator that PostgreSQL chooses, or <see langword="null"/> when it is not certain.</summary>
    /// <param name="candidates">Those that have the name, in the order of the search path.</param>
    /// <param name="left">The type on the left, or <see langword="null"/> for an operator with nothing there.</param>
    /// <param name="right">The type on the right.</param>
    public CatalogOperator? Choose(IEnumerable<CatalogOperator> candidates, QualifiedName? left, QualifiedName right)
    {
        if (left is null)
        {
            return Choose(candidates.Where(item => item.Left is null), item => [item.Right], [right]);
        }

        // When it exists, the operator for two values of the same type is the one.
        var known = left.Equals(Untyped) ? right : right.Equals(Untyped) ? left : null;
        return (known is null ? null : candidates.FirstOrDefault(item => known.Equals(item.Left) && known.Equals(item.Right)))
            ?? Choose(candidates.Where(item => item.Left is not null), item => [item.Left!, item.Right], [left, right]);
    }

    /// <summary>The function that PostgreSQL chooses, or <see langword="null"/> when it is not certain.</summary>
    public CatalogRoutine? Choose(IEnumerable<CatalogRoutine> candidates, IReadOnlyCollection<Node> arguments)
    {
        ImmutableArray<QualifiedName?> types = [.. arguments.Select(TypeOf)];
        return types.Contains(null) ? null : Choose(candidates, [.. types.OfType<QualifiedName>()]);
    }

    /// <summary>The function that PostgreSQL chooses for these types, or <see langword="null"/> when it is not certain.</summary>
    public CatalogRoutine? Choose(IEnumerable<CatalogRoutine> candidates, ImmutableArray<QualifiedName> types) => Choose(
        candidates.Where(item => item.CallArguments.Count() >= types.Length && item.CallArguments.All(argument => argument.Mode != CatalogArgumentMode.Variadic)),
        item => [.. item.CallArguments.Take(types.Length).Select(argument => argument.Type)], types);

    /// <summary>The type that values get when they must have the same one (<c>select_common_type</c>).</summary>
    /// <returns><see langword="null"/> when there is none, or when it is not certain.</returns>
    public QualifiedName? CommonType(IEnumerable<Node> nodes) => CommonType([.. nodes.Select(TypeOf)]);

    /// <summary>The type that values get when they must have the same one.</summary>
    /// <param name="types">Their types.</param>
    public QualifiedName? CommonType(ImmutableArray<QualifiedName?> types)
    {
        if (types.Distinct().Skip(1).Any())
        {
            types = [.. types.Select(type => type is null ? null : BaseOf(type))];
        }

        QualifiedName? result = null;
        foreach (var type in types)
        {
            if (type is null)
            {
                return null;
            }

            // The first one stays, unless another one can hold its values.
            result = type.Equals(Untyped) || type.Equals(result) ? result
                : result is null || (Find(result) is { IsPreferred: false } && IsImplicit(result, type) && !IsImplicit(type, result)) ? type
                : result;
        }

        return result is null ? Text : types.All(type => Accepts(result, type!)) ? result : null;
    }

    /// <summary>The type of the elements of an array.</summary>
    public QualifiedName? ElementOf(QualifiedName? array) => array is null ? null
        : array.Equals(Untyped) ? Untyped
        : Find(array) is { Category: 'A', Element: { } element } ? element
        : array.Name.StartsWith('_') ? array.Qualifier!.Append(array.Name[1..])
        : null;

    /// <summary>The functions that a call can mean.</summary>
    public CatalogAnswer<CatalogRoutine> FindRoutines(FuncCall call) =>
        catalog.ResolveRoutines(new([.. call.Funcname.Select(part => part.String.Sval)]), searchPath, CountOf(call));

    /// <summary>How many arguments a call gives. What is after <c>WITHIN GROUP</c> counts too.</summary>
    public static int CountOf(FuncCall call) => call.Args.Count + (call.AggWithinGroup ? call.AggOrder.Count : 0);

    /// <summary>Whether something can be called by a name.</summary>
    public bool IsKnownFunction(string name) => !catalog.ResolveRoutines(new(name), searchPath, 1).IsAbsent;

    /// <summary>Whether a name with one argument is certainly a function that is not one of PostgreSQL.</summary>
    public bool IsOwnFunction(string name) => catalog.ResolveRoutines(new(name), searchPath, 1).Items is { IsEmpty: false } found && found.All(item => IsOwn(item.Name));

    /// <summary>The type that a parameter or a result has in a call: <c>anyelement</c> depends on the arguments.</summary>
    /// <param name="routine">The function.</param>
    /// <param name="type">One of its types.</param>
    /// <param name="arguments">What the call gives.</param>
    /// <returns><see langword="null"/> when it is not certain.</returns>
    public QualifiedName? Actual(CatalogRoutine routine, QualifiedName type, IReadOnlyList<Node> arguments)
    {
        if (!IsAny(type))
        {
            return type;
        }

        var parameters = routine.CallArguments.ToList();
        QualifiedName? element = null;
        for (var index = 0; index < arguments.Count && parameters.Count > 0; index++)
        {
            var parameter = parameters[Math.Min(index, parameters.Count - 1)];
            if (!IsAny(parameter.Type) || TypeOf(arguments[index]) is not { } given || given.Equals(Untyped))
            {
                continue;
            }

            if (parameter.Mode != CatalogArgumentMode.Variadic && parameter.Type.Equals(type))
            {
                return type.Name is "anyarray" or "anycompatiblearray" ? BaseOf(given) : given;
            }

            element ??= parameter.Type.Name switch
            {
                "anyarray" or "anycompatiblearray" when parameter.Mode != CatalogArgumentMode.Variadic => ElementOf(BaseOf(given)),
                "anyrange" or "anycompatiblerange" => Find(BaseOf(given))?.Element,
                "anymultirange" or "anycompatiblemultirange" => Find(BaseOf(given))?.Element is { } range ? type.Name.EndsWith("range", StringComparison.Ordinal) ? range : Find(range)?.Element : null,
                "any" => null,
                _ => given,
            };
        }

        return element is null ? null : type.Name switch
        {
            "anyarray" or "anycompatiblearray" => ArrayOf(element),
            "anyelement" or "anynonarray" or "anyenum" or "anycompatible" or "anycompatiblenonarray" => element,
            "anyrange" or "anycompatiblerange" when parameters.Exists(parameter => parameter.Type.Name.EndsWith("multirange", StringComparison.Ordinal)) => element,
            _ => null,
        };
    }

    /// <summary>The complete name of a type, or <see langword="null"/> when nobody knows it here.</summary>
    public QualifiedName? Resolve(TypeName type)
    {
        var name = new QualifiedName([.. type.Names.Select(part => part.String.Sval)]);
        return catalog.ResolveType(name, searchPath) is not { IsFound: true } answer ? null
            : type.ArrayBounds.Count == 0 ? answer.Items[0].Name
            : ArrayOf(answer.Items[0].Name);
    }

    /// <summary>Whether a conversion always gives the same result, or <see langword="null"/> when nobody knows.</summary>
    public CatalogVolatility? VolatilityOf(TypeCast cast) => TypeOf(cast.Arg) is { } from && Resolve(cast.TypeName) is { } to ? VolatilityOf(from, to) : null;

    /// <summary>Whether an operator always gives the same result, or <see langword="null"/> when nobody knows.</summary>
    /// <param name="candidates">Those that have the name, in the order of the search path.</param>
    /// <param name="left">What is on the left, or <see langword="null"/> for an operator with nothing there.</param>
    /// <param name="rightType">The type on the right.</param>
    public CatalogVolatility? VolatilityOf(IEnumerable<CatalogOperator> candidates, Node? left, QualifiedName? rightType)
    {
        var leftType = TypeOf(left);
        if (rightType is null || (left is not null && leftType is null) || Choose(candidates, leftType, rightType) is not { } chosen)
        {
            return null;
        }

        // PostgreSQL replaces text || anything by the conversion of the other side to a text.
        return chosen.Name.Name != "||" ? chosen.Volatility
            : chosen.Right.Name == "anynonarray" ? VolatilityOf(rightType, Text)
            : chosen.Left?.Name == "anynonarray" ? VolatilityOf(leftType!, Text)
            : chosen.Volatility;
    }

    private CatalogVolatility? VolatilityOf(QualifiedName from, QualifiedName to)
    {
        // PostgreSQL converts a text between quotes once, when it reads the statement.
        (from, to) = (BaseOf(from), BaseOf(to));
        if (from.Equals(Untyped) || from.Equals(to))
        {
            return CatalogVolatility.Immutable;
        }

        if (catalog.FindCasts(from, to).Items.FirstOrDefault() is { } cast)
        {
            return cast.Volatility;
        }

        if (Find(from) is not { } source || Find(to) is not { } target)
        {
            return null;
        }

        if (source.Kind == CatalogTypeKind.Array && target.Kind == CatalogTypeKind.Array)
        {
            return source.Element is { } item && target.Element is { } other ? VolatilityOf(item, other) : null;
        }

        // Anything else goes through a text. The functions for that of all enumerations, arrays, rows and ranges are STABLE.
        var output = source.Kind == CatalogTypeKind.Base ? source.OutputVolatility : CatalogVolatility.Stable;
        var input = target.Kind == CatalogTypeKind.Base ? target.InputVolatility : CatalogVolatility.Stable;
        return output > input ? output : input;
    }

    private QualifiedName? TypeOfElsewhere(Node node) => DeepRecursion.Run(() => TypeOf(node));

    private QualifiedName? FindType(Node node)
    {
        switch (node.NodeCase)
        {
            case Node.NodeOneofCase.ColumnRef:
                return typeOfColumn(node.ColumnRef) is { } written
                    ? Comparison.Normalization.SqlTree.ParseNode($"NULL::{written}") is TypeCast { TypeName: { } type } ? Resolve(type) : null
                    : typeOfOther?.Invoke(node);
            case Node.NodeOneofCase.TypeCast:
                return Resolve(node.TypeCast.TypeName);
            case Node.NodeOneofCase.CollateClause:
                return TypeOf(node.CollateClause.Arg);
            case Node.NodeOneofCase.BoolExpr or Node.NodeOneofCase.NullTest or Node.NodeOneofCase.BooleanTest:
                return Boolean;
            case Node.NodeOneofCase.AConst:
                return node.AConst switch
                {
                    { Isnull: true } or { ValCase: A_Const.ValOneofCase.Sval } => Untyped,
                    { ValCase: A_Const.ValOneofCase.Boolval } => Boolean,
                    { ValCase: A_Const.ValOneofCase.Bsval } => InSystemSchema("bit"),
                    { ValCase: A_Const.ValOneofCase.Fval, Fval.Fval: var number } => InSystemSchema(int.TryParse(number, CultureInfo.InvariantCulture, out _) ? "int4" : long.TryParse(number, CultureInfo.InvariantCulture, out _) ? "int8" : "numeric"),
                    _ => InSystemSchema("int4"),
                };
            case Node.NodeOneofCase.CoalesceExpr:
                return CommonType(node.CoalesceExpr.Args);
            case Node.NodeOneofCase.MinMaxExpr:
                return CommonType(node.MinMaxExpr.Args);
            case Node.NodeOneofCase.CaseExpr:
                var results = node.CaseExpr.Args.Select(when => when.CaseWhen.Result);
                return CommonType(node.CaseExpr.Defresult is { } other ? results.Prepend(other) : results);
            case Node.NodeOneofCase.AArrayExpr:
                return CommonType(node.AArrayExpr.Elements) is { } element ? ElementOf(element) is null ? ArrayOf(element) : element : null;
            case Node.NodeOneofCase.AIndirection when node.AIndirection.Indirection is [{ AIndices: { IsSlice: false } }]:
                return ElementOf(TypeOf(node.AIndirection.Arg));
            case Node.NodeOneofCase.FuncCall:
                var candidates = FindRoutines(node.FuncCall);
                ImmutableArray<Node> arguments = [.. node.FuncCall.Args, .. node.FuncCall.AggWithinGroup ? node.FuncCall.AggOrder.Select(order => order.SortBy.Node) : []];
                if (Choose(candidates.Items, arguments) is { } routine)
                {
                    return routine.Returns is { } returned ? Actual(routine, returned, arguments) : null;
                }

                // Whatever PostgreSQL chooses, the result can be the same.
                return candidates.IsComplete && candidates.Items.Select(item => item.Returns).Distinct().ToList() is [{ } always] && !IsAny(always) ? always : null;
            case Node.NodeOneofCase.RowExpr:
                return InSystemSchema("record");
            case Node.NodeOneofCase.SqlvalueFunction:
                return node.SqlvalueFunction.Op switch
                {
                    SQLValueFunctionOp.SvfopCurrentDate => InSystemSchema("date"),
                    SQLValueFunctionOp.SvfopCurrentTime or SQLValueFunctionOp.SvfopCurrentTimeN => InSystemSchema("timetz"),
                    SQLValueFunctionOp.SvfopCurrentTimestamp or SQLValueFunctionOp.SvfopCurrentTimestampN => InSystemSchema("timestamptz"),
                    SQLValueFunctionOp.SvfopLocaltime or SQLValueFunctionOp.SvfopLocaltimeN => InSystemSchema("time"),
                    SQLValueFunctionOp.SvfopLocaltimestamp or SQLValueFunctionOp.SvfopLocaltimestampN => InSystemSchema("timestamp"),
                    _ => InSystemSchema("name"),
                };
            case Node.NodeOneofCase.AExpr when node.AExpr.Kind is not (A_Expr_Kind.AexprOp or A_Expr_Kind.AexprNullif):
                return Boolean;
            case Node.NodeOneofCase.AExpr:
                var symbol = new QualifiedName([.. node.AExpr.Name.Select(part => part.String.Sval)]);
                var left = TypeOf(node.AExpr.Lexpr);
                var chosen = TypeOf(node.AExpr.Rexpr) is { } right && (node.AExpr.Lexpr is null || left is not null) ? Choose(catalog.ResolveOperators(symbol, searchPath).Items, left, right) : null;

                // NULLIF gives its first value, in the type that the operator compares.
                return node.AExpr.Kind != A_Expr_Kind.AexprNullif ? Known(chosen?.Result)
                    : chosen?.Left is { } compared && IsAny(compared) ? left
                    : chosen?.Left;
            default:
                return typeOfOther?.Invoke(node);
        }

        // A result such as anyelement depends on the arguments.
        static QualifiedName? Known(QualifiedName? type) => type is null || IsAny(type) ? null : type;
    }

    private T? Choose<T>(IEnumerable<T> candidates, Func<T, ImmutableArray<QualifiedName>> signatureOf, ImmutableArray<QualifiedName> types)
        where T : class
    {
        // The first schema of the search path hides the same signature in others.
        var possible = candidates.Select(item => (Item: item, Signature: signatureOf(item))).DistinctBy(item => string.Join(',', item.Signature)).ToList();
        if (possible.Find(item => item.Signature.SequenceEqual(types)) is { Item: { } exact })
        {
            return exact;
        }

        // The values of a domain have the operators of its type.
        possible = possible.FindAll(item => item.Signature.Zip(types).All(pair => Accepts(pair.First, pair.Second) || Accepts(pair.First, BaseOf(pair.Second))));
        types = [.. types.Select(BaseOf)];
        possible = Best(item => item.Signature.Zip(types).Count(pair => pair.First.Equals(pair.Second)));
        possible = Best(item => item.Signature.Zip(types).Count(pair => !pair.Second.Equals(Untyped) && (pair.First.Equals(pair.Second)
            || (Find(pair.First) is { IsPreferred: true } preferred && preferred.Category == Find(pair.Second)?.Category))));

        // A text between quotes is a text when it can be.
        possible = Best(item => item.Signature.Zip(types).Count(pair => pair.Second.Equals(Untyped) && Find(pair.First)?.Category == 'S'));
        possible = Best(item => item.Signature.Zip(types).Count(pair => pair.Second.Equals(Untyped) && Find(pair.First) is { IsPreferred: true }));
        return possible is [var only] ? only.Item : null;

        List<(T Item, ImmutableArray<QualifiedName> Signature)> Best(Func<(T Item, ImmutableArray<QualifiedName> Signature), int> count) =>
            possible.Count < 2 ? possible : [.. possible.GroupBy(count).MaxBy(group => group.Key)!];
    }

    /// <summary>The type under a domain, or the type itself.</summary>
    public QualifiedName BaseOf(QualifiedName type)
    {
        // Two domains can be on each other in a script. Something else reports it.
        for (var steps = 0; steps < 100 && Find(type) is { Kind: CatalogTypeKind.Domain, Base: { } next }; steps++)
        {
            type = next;
        }

        return type;
    }

    private bool Accepts(QualifiedName parameter, QualifiedName type) =>
        type.Equals(Untyped) || type.Equals(parameter)
        || (IsAny(parameter) ? CanStandFor(parameter.Name, Find(type)) : IsImplicit(type, parameter));

    private static bool CanStandFor(string any, CatalogType? type) => any switch
    {
        _ when type is null => true,
        "anyarray" or "anycompatiblearray" => type.Category == 'A',
        "anynonarray" or "anycompatiblenonarray" => type.Category != 'A',
        "anyrange" or "anycompatiblerange" => type.Kind == CatalogTypeKind.Range,
        "anymultirange" or "anycompatiblemultirange" => type.Kind == CatalogTypeKind.Multirange,
        "anyenum" => type.Kind == CatalogTypeKind.Enum,
        _ => true,
    };

    /// <summary>Whether a value can go where another type is wanted, as in a column, or <see langword="null"/> when nobody knows.</summary>
    public bool? CanAssign(QualifiedName from, QualifiedName to)
    {
        (from, to) = (BaseOf(from), BaseOf(to));
        if (from.Equals(Untyped) || from.Equals(to))
        {
            return true;
        }

        if (Find(from) is not { Kind: not (CatalogTypeKind.Pseudo or CatalogTypeKind.Composite) } source || Find(to) is not { Kind: not (CatalogTypeKind.Pseudo or CatalogTypeKind.Composite) } target)
        {
            return null;
        }

        // Everything can become a text.
        var casts = catalog.FindCasts(from, to);
        return target.Category == 'S' || casts.Items.Any(cast => cast.Context != CatalogCastContext.Explicit) ? true
            : source.Kind == CatalogTypeKind.Array && target.Kind == CatalogTypeKind.Array && source.Element is { } item && target.Element is { } other ? CanAssign(item, other)
            : casts.Extensions.IsEmpty ? false : null;
    }

    private bool IsImplicit(QualifiedName from, QualifiedName to) =>
        catalog.FindCasts(from, to).Items.Any(cast => cast.Context == CatalogCastContext.Implicit)

        // An array becomes another one when its elements can.
        || (from.Name.StartsWith('_') && to.Name.StartsWith('_') && ElementOf(from) is { } source && ElementOf(to) is { } target && IsImplicit(source, target));

    /// <summary>The type of an array.</summary>
    public QualifiedName ArrayOf(QualifiedName element) => Find(element)?.Array ?? element.Qualifier!.Append("_" + element.Name);

    private CatalogType? Find(QualifiedName type) => catalog.FindTypes(type).Items.FirstOrDefault();

    private static bool IsAny(QualifiedName type) => !IsOwn(type) && type.Name.StartsWith("any", StringComparison.Ordinal);

    private static QualifiedName InSystemSchema(string name) => new(CatalogPack.SystemSchema, name);
}
