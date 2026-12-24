using System.Collections;
using System.Collections.Immutable;
using Google.Protobuf;
using PGDT.Catalogs;
using PGDT.Comparison.Normalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Expressions;

/// <summary>
/// Gives every name in an SQL expression its schema, as PostgreSQL does when it stores the expression, and records what
/// the expression uses.
/// </summary>
/// <param name="element">What has the expression.</param>
/// <param name="table">The table whose columns it can use, or <see langword="null"/> when it cannot use any.</param>
/// <param name="context">Looks names up.</param>
/// <param name="mustBeImmutable">Whether PostgreSQL stores the results, and so refuses a function that can give another one tomorrow.</param>
internal sealed class ExpressionResolver(ElementBuilder element, ElementId? table, ResolutionContext context, bool mustBeImmutable = false)
{
    /// <summary>PGDT2010: a type that does not exist.</summary>
    public static readonly DiagnosticDescriptor UnknownType = new("PGDT2010", DiagnosticSeverity.Error);

    /// <summary>PGDT2011: a function that does not exist.</summary>
    public static readonly DiagnosticDescriptor UnknownFunction = new("PGDT2011", DiagnosticSeverity.Error);

    /// <summary>PGDT2012: a column that does not exist.</summary>
    public static readonly DiagnosticDescriptor UnknownColumn = new("PGDT2012", DiagnosticSeverity.Error);

    /// <summary>PGDT2013: a collation that does not exist.</summary>
    public static readonly DiagnosticDescriptor UnknownCollation = new("PGDT2013", DiagnosticSeverity.Error);

    /// <summary>PGDT2014: a table or a sequence that does not exist.</summary>
    public static readonly DiagnosticDescriptor UnknownRelation = new("PGDT2014", DiagnosticSeverity.Error);

    /// <summary>PGDT2015: a column in a default value.</summary>
    public static readonly DiagnosticDescriptor ColumnInDefault = new("PGDT2015", DiagnosticSeverity.Error);

    /// <summary>PGDT2017: a collation for a type without any.</summary>
    public static readonly DiagnosticDescriptor NoCollation = new("PGDT2017", DiagnosticSeverity.Error);

    /// <summary>PGDT2016: a generated column that uses another one, or itself.</summary>
    public static readonly DiagnosticDescriptor GeneratedFromGenerated = new("PGDT2016", DiagnosticSeverity.Error);

    /// <summary>PGDT2030: a comparison that cannot name the operator of an extension that it uses.</summary>
    public static readonly DiagnosticDescriptor HiddenOperator = new("PGDT2030", DiagnosticSeverity.Error);

    /// <summary>PGDT2024: a query inside an expression that PostgreSQL computes for one row.</summary>
    public static readonly DiagnosticDescriptor QueryInside = new("PGDT2024", DiagnosticSeverity.Error);

    /// <summary>PGDT2025: a function whose result can change, in an index or a generated column.</summary>
    public static readonly DiagnosticDescriptor NotImmutable = new("PGDT2025", DiagnosticSeverity.Error);

    /// <summary>PGDT2031: an aggregate where there is only one row.</summary>
    public static readonly DiagnosticDescriptor AggregateInside = new("PGDT2031", DiagnosticSeverity.Error);

    // They are STABLE, but PostgreSQL replaces them by the conversion to a text and by the function for a text, which are not.
    private static readonly ImmutableHashSet<string> InlinedFunctions = ["quote_literal", "quote_nullable"];

    // Their argument is the name of a sequence, even without a cast.
    private static readonly ImmutableHashSet<string> SequenceFunctions = ["nextval", "currval", "setval"];

    private readonly ICatalog _catalog = context.Services.Get<ICatalog>();
    private readonly CallTypes _calls = new(context.Services.Get<ICatalog>(), context.Options.SearchPath, column => FindType(column, table, context));

    /// <summary>The expression with complete names.</summary>
    public string Resolve(string sql)
    {
        if (SqlTree.ParseNode(sql) is not { } node)
        {
            return sql;
        }

        if (node is SelectStmt)
        {
            Report(QueryInside, ExpressionMessages.PGDT2024(element.Id));
            return sql;
        }

        // The root can be a type or a constant, which has no parent to hold it. An expression can become another one.
        var root = node is A_Expr expression ? new Node { AExpr = expression } : node;
        Visit(root);
        return PostgresSqlParser.Instance.Deparse(root is Node holder ? holder.Unwrap()! : root);
    }

    /// <summary>The column that an expression gives as it is: a conversion to the type that it already has does nothing.</summary>
    /// <returns><see langword="null"/> for any other expression.</returns>
    public ElementId? FindBareColumn(string sql) => SqlTree.ParseNode($"ROW({sql})") is RowExpr { Args: [var only] } ? FindBareColumn(only) : null;

    /// <summary>Whether a condition is the constant <c>true</c>.</summary>
    public static bool IsTrue(string sql) => SqlTree.ParseNode($"ROW({sql})") is RowExpr { Args: [var only] } && only switch
    {
        { AConst: { ValCase: A_Const.ValOneofCase.Boolval, Boolval.Boolval: true } } => true,
        { TypeCast: { Arg.AConst: { ValCase: A_Const.ValOneofCase.Sval, Sval.Sval: var text }, TypeName: { ArrayBounds.Count: 0, Names: [.., { String.Sval: "bool" }] } } } =>
            text.Trim().ToLowerInvariant() is "1" or "on" or "t" or "tr" or "tru" or "true" or "y" or "ye" or "yes",
        _ => false,
    };

    /// <summary>The type with a complete name, as PostgreSQL writes it.</summary>
    public string ResolveType(string type)
    {
        if (SqlTree.ParseNode($"NULL::{type}") is not TypeCast { TypeName: { } name })
        {
            return type;
        }

        Resolve(name);
        return SqlTree.NameOf(name);
    }

    /// <summary>The name in a type, without its length.</summary>
    public static QualifiedName TypeNameOf(string type) => SqlTree.ParseNode($"NULL::{type}") is TypeCast { TypeName: { } name }
        ? name.ArrayBounds.Count == 0 ? NameOf(name.Names) : new([.. NameOf(name.Names).Parts[..^1], "_" + name.Names[^1].String.Sval])
        : new(type);

    /// <summary>Reports a collation on a type that is not a text.</summary>
    public void CheckCollation(string type)
    {
        if (SqlTree.ParseNode($"NULL::{type}") is not TypeCast { TypeName: { } name } || _catalog.ResolveType(NameOf(name.Names), context.Options.SearchPath) is not { IsFound: true } answer)
        {
            return;
        }

        // The category S has the types of texts. A domain, a range or an array has the collation of what it is made of.
        var found = answer.Items[0];
        if (found is { Category: not 'S', Element: null, Base: null, Kind: CatalogTypeKind.Base } && found.Name.Parts[0] == CatalogPack.SystemSchema)
        {
            Report(NoCollation, ExpressionMessages.PGDT2017(type));
        }
    }

    /// <summary>The complete name of a collation, or <see langword="null"/> for the one that every type has.</summary>
    public string? ResolveCollation(string collation)
    {
        var found = FindCollation(collation);
        return found is { Parts: [CatalogPack.SystemSchema, "default"] } ? null : found.ToString();
    }

    /// <summary>The complete name of a collation.</summary>
    public QualifiedName FindCollation(string collation)
    {
        var name = QualifiedName.Parse(collation);
        var answer = _catalog.ResolveName(CatalogNameKind.Collation, name, context.Options.SearchPath);
        if (answer.IsAbsent)
        {
            Report(UnknownCollation, ExpressionMessages.PGDT2013(name));
        }

        return answer.IsFound ? answer.Items[0] : name;
    }

    private void Visit(IMessage node)
    {
        if (!DeepRecursion.HasRoom)
        {
            VisitElsewhere(node);
            return;
        }

        switch (node)
        {
            case Node { AExpr: { } comparison } wrapper when Operands.Split(comparison, _calls) is { } split:
                if (split.BoolExpr is { } several)
                {
                    wrapper.BoolExpr = several;
                }
                else
                {
                    wrapper.AExpr = split.AExpr;
                }

                Visit(wrapper);
                return;
            case Node { NodeCase: not Node.NodeOneofCase.None } wrapper:
                Visit(wrapper.Unwrap()!);
                return;
            case TypeName type:
                Resolve(type);
                return;
            case ColumnRef column:
                Resolve(column);
                return;
            case FuncCall function:
                Resolve(function);
                break;
            case A_Expr expression:
                ResolveOperator(expression);
                break;
            case CollateClause collate:
                ResolveCollation(collate);
                break;
            case CaseExpr { Arg: { } compared } choice:
                foreach (var when in choice.Args)
                {
                    var comparison = new A_Expr { Kind = A_Expr_Kind.AexprNullif, Lexpr = compared, Rexpr = when.CaseWhen.Expr };
                    comparison.Name.Add(new Node { String = new() { Sval = "=" } });
                    ResolveOperator(comparison);
                }

                break;
            case SubLink:
                Report(QueryInside, ExpressionMessages.PGDT2024(element.Id));
                return;
            case TypeCast conversion when mustBeImmutable && _calls.VolatilityOf(conversion) is not (null or CatalogVolatility.Immutable):
                Report(NotImmutable, ExpressionMessages.PGDT2025(PostgresSqlParser.Instance.Deparse(conversion)));
                break;
            case SQLValueFunction value when mustBeImmutable:
                Report(NotImmutable, ExpressionMessages.PGDT2025(PostgresSqlParser.Instance.Deparse(value)));
                break;
            case TypeCast { Arg.AConst: { ValCase: A_Const.ValOneofCase.Sval } constant } cast when cast.TypeName.Names[^1].String.Sval == "regclass" && cast.TypeName.ArrayBounds.Count == 0:
                ResolveRelation(constant);
                break;
        }

        foreach (var field in node.Descriptor.Fields.InFieldNumberOrder())
        {
            // Names that are already complete are texts in lists, which have nothing to visit.
            switch (field.Accessor.GetValue(node))
            {
                case IMessage message:
                    Visit(message);
                    break;
                case IList list:
                    foreach (var item in list.OfType<IMessage>())
                    {
                        Visit(item);
                    }

                    break;
            }
        }
    }

    private void VisitElsewhere(IMessage node) => DeepRecursion.Run(() =>
    {
        Visit(node);
        return true;
    });

    private void Resolve(TypeName type)
    {
        var name = NameOf(type.Names);

        // A table is also the type of its rows. The types of PostgreSQL come first: a table can have the name date.
        if (!(name.Parts.Length == 1 && _catalog.FindTypes(new(CatalogPack.SystemSchema, name.Name)).IsFound)
            && context.Find(name, TableKind.RelationScope) is [{ Kind: not Sequences.SequenceKind.KindId } relation, ..])
        {
            context.AddDependency(element.Id, relation, location: element.Origin);
            Replace(type.Names, relation.Name);
            return;
        }

        var answer = _catalog.ResolveType(name, context.Options.SearchPath);
        if (answer.IsFound)
        {
            Replace(type.Names, answer.Items[0].Name);
        }
        else if (answer.IsAbsent)
        {
            Report(UnknownType, ExpressionMessages.PGDT2010(name));
        }
    }

    private void Resolve(FuncCall function)
    {
        var name = NameOf(function.Funcname);

        // EXTRACT and the like are not names that a script can hide.
        if (function.Funcformat == CoercionForm.CoerceSqlSyntax)
        {
            CheckImmutable(name, _catalog.ResolveRoutines(name, context.Options.SearchPath, function.Args.Count), function);
            return;
        }

        if (SequenceFunctions.Contains(name.Name) && function.Args is [{ AConst: { ValCase: A_Const.ValOneofCase.Sval } sequence }, ..])
        {
            ResolveRelation(sequence);
        }

        var answer = _catalog.ResolveRoutines(name, context.Options.SearchPath, function.Args.Count);
        if (answer.IsFound)
        {
            Replace(function.Funcname, Choose(answer.Items, function).Name);
            if (answer.Items.All(routine => routine.Kind is CatalogRoutineKind.Aggregate or CatalogRoutineKind.Window))
            {
                Report(AggregateInside, ExpressionMessages.PGDT2031(name));
            }
            else
            {
                CheckImmutable(name, answer, function);
            }
        }
        else if (answer.IsAbsent)
        {
            Report(UnknownFunction, ExpressionMessages.PGDT2011(name, function.Args.Count));
        }
    }

    private void CheckImmutable(QualifiedName name, CatalogAnswer<CatalogRoutine> answer, FuncCall function)
    {
        // When one of them would do, only the types of the arguments can tell. PostgreSQL replaces some functions by what they do.
        if (mustBeImmutable && answer is { IsFound: true, IsComplete: true } && !InlinedFunctions.Contains(name.Name)
            && (_calls.Choose(answer.Items, function.Args) is { } chosen ? [chosen] : answer.Items).All(routine => routine.Volatility != CatalogVolatility.Immutable))
        {
            Report(NotImmutable, ExpressionMessages.PGDT2025(name));
        }
    }

    private void CheckImmutable(A_Expr expression)
    {
        if (!mustBeImmutable)
        {
            return;
        }

        var (name, pairs) = Operands.ComparisonsOf(expression);
        var candidates = _catalog.ResolveOperators(name, context.Options.SearchPath).Items;
        if (pairs.Any(pair => _calls.VolatilityOf(candidates, pair.Left, Operands.TypeOf(expression, pair.Right, _calls)) is not (null or CatalogVolatility.Immutable)))
        {
            Report(NotImmutable, ExpressionMessages.PGDT2025(PostgresSqlParser.Instance.Deparse(expression)));
        }
    }

    private ElementId? FindBareColumn(Node node) => node switch
    {
        { ColumnRef: { } column } => FindColumn(column)?.Id,
        // PostgreSQL keeps a conversion that only forgets the length.
        { TypeCast: { TypeName.Typmods: var length } cast } when FindBareColumn(cast.Arg) is { } id && context.Symbols.Find(id)!.Get(ColumnKind.Type) is { } type
            && _calls.Resolve(cast.TypeName) is { } target && target.Equals(_calls.TypeOf(cast.Arg)) && HasLength(type) == length.Count > 0
            && (length.Count == 0 || TypeNameNormalizer.Normalize(SqlTree.NameOf(cast.TypeName)) == TypeNameNormalizer.Normalize(type)) => id,

        // int4(a) is the same conversion.
        { FuncCall: { Args: [var argument], AggFilter: null, Over: null } call } when FindBareColumn(argument) is { } id && _calls.TypeOf(argument) is { } type && !HasLength(context.Symbols.Find(id)!.Get(ColumnKind.Type)!)
            && (NameOf(call.Funcname) is var name && (name.Equals(type) || name.Equals(new(type.Name)))) => id,
        _ => null,
    };

    private static bool HasLength(string type) => type.Contains('(', StringComparison.Ordinal);

    /// <summary>The column of the table, or <see langword="null"/> for the row and for what does not exist.</summary>
    private Element? FindColumn(ColumnRef column)
    {
        if (table is null || !column.Fields.All(field => field.String is not null))
        {
            return null;
        }

        var name = NameOf(column.Fields);
        return name.Qualifier is not { } qualifier || qualifier.Equals(table.Name) || (qualifier.Parts.Length == 1 && qualifier.Name == table.Name.Name)
            ? context.Symbols.Find(ColumnKind.IdOf(table.Name, name.Name)) : null;
    }

    /// <summary>An extension can have a version of a function of PostgreSQL for its own type.</summary>
    private CatalogRoutine Choose(ImmutableArray<CatalogRoutine> candidates, FuncCall function)
    {
        if (candidates.All(item => item.Name.Qualifier!.Equals(candidates[0].Name.Qualifier)))
        {
            return candidates[0];
        }

        ImmutableArray<QualifiedName?> types = [.. function.Args.Select(_calls.TypeOf)];
        return _calls.Choose(candidates, function.Args)
            ?? (types.Contains(null) ? candidates.FirstOrDefault(item => item.CallArguments.Zip(types).Any(pair => CallTypes.IsOwn(pair.Second) && pair.First.Type.Equals(pair.Second))) : null)
            ?? candidates[0];
    }

    private void ResolveOperator(A_Expr expression)
    {
        CheckImmutable(expression);

        // PostgreSQL finds its own operators without a schema, and writes OPERATOR(app.+) for others.
        var answer = _catalog.ResolveOperators(NameOf(expression.Name), context.Options.SearchPath);
        if (!answer.IsFound || answer.Items.All(item => !CallTypes.IsOwn(item.Name)))
        {
            return;
        }

        // An extension can have = for its own type. Nothing else in the statement says so once the names have a schema,
        // and PostgreSQL would then compare two texts.
        ImmutableArray<QualifiedName> names = [.. Operands.Of(expression).Select(pair => Choose(answer.Items, _calls.TypeOf(pair.Left), Operands.TypeOf(expression, pair.Right, _calls), pair.Left is null)).Distinct()];
        if (names.All(name => !CallTypes.IsOwn(name)))
        {
            return;
        }

        if (names is [var name] && Operands.Use(expression, name))
        {
            return;
        }

        Report(HiddenOperator, ExpressionMessages.PGDT2030(names.First(CallTypes.IsOwn)));
    }

    private QualifiedName Choose(ImmutableArray<CatalogOperator> candidates, QualifiedName? left, QualifiedName? right, bool isUnary)
    {
        var chosen = right is null || (left is null && !isUnary)

            // Nobody knows one of the types. PostgreSQL refuses this one if it is wrong, where another one could compare
            // in another way without a word.
            ? candidates.FirstOrDefault(item => CallTypes.IsOwn(item.Name) && ((CallTypes.IsOwn(left) && left!.Equals(item.Left)) || (CallTypes.IsOwn(right) && right!.Equals(item.Right))))
            : _calls.Choose(candidates, left, right);
        return (chosen ?? candidates.FirstOrDefault(item => !CallTypes.IsOwn(item.Name)) ?? candidates[0]).Name;
    }

    /// <summary>The operator that an exclusion constraint uses, with its schema when it is not one of PostgreSQL.</summary>
    /// <param name="name">What the script says.</param>
    /// <param name="key">The expression that it compares.</param>
    public QualifiedName FindOperator(QualifiedName name, string key)
    {
        var answer = _catalog.ResolveOperators(name, context.Options.SearchPath);
        var type = SqlTree.ParseNode($"ROW({key})") is RowExpr { Args: [var only] } ? _calls.TypeOf(only) : null;
        return answer.IsFound ? Choose(answer.Items, type, type, isUnary: false) : name;
    }

    /// <summary>The type of a column of the table, as the script writes it.</summary>
    private static string? FindType(ColumnRef column, ElementId? table, ResolutionContext context) => table is not null && column.Fields.All(field => field.String is not null)
        ? context.Symbols.Find(ColumnKind.IdOf(table.Name, column.Fields[^1].String.Sval))?.Get(ColumnKind.Type) : null;

    private void Resolve(ColumnRef column)
    {
        var isRow = column.Fields is [.., { NodeCase: Node.NodeOneofCase.AStar }];
        if (isRow && column.Fields.Count == 1)
        {
            return;
        }

        var name = NameOf(column.Fields.Where(field => field.String is not null));
        if (table is not null && (name.Equals(table.Name) || name.Equals(new(table.Name.Name)))
            && (isRow || context.Symbols.Find(ColumnKind.IdOf(table.Name, name.Name)) is null))
        {
            // The whole row, which PostgreSQL writes t.*.
            Replace(column.Fields, new(name.Name));
            column.Fields.Add(new Node { AStar = new() });
            return;
        }

        var isOwn = table is not null && (name.Qualifier is not { } qualifier
            || qualifier.Equals(table.Name) || (qualifier.Parts.Length == 1 && qualifier.Name == table.Name.Name));
        if (isOwn && context.Symbols.Find(ColumnKind.IdOf(table!.Name, name.Name)) is { } found)
        {
            if (found.Get(ColumnKind.Generated) is not null && element.Id.Kind == ColumnKind.KindId)
            {
                Report(GeneratedFromGenerated, ExpressionMessages.PGDT2016(element.Id, found.Id));
            }
            else if (!found.Id.Equals(element.Id))
            {
                // PostgreSQL drops a check or an index with its columns, but not a generated column.
                context.AddDependency(element.Id, found.Id, element.Id.Kind != ColumnKind.KindId ? DependencyKind.Automatic : DependencyKind.Normal, location: element.Origin);
            }

            Replace(column.Fields, new(name.Name));
            return;
        }

        // The only system column that an expression can use.
        if (isOwn && name.Name == "tableoid")
        {
            return;
        }

        if (table is null)
        {
            Report(ColumnInDefault, ExpressionMessages.PGDT2015(name));
        }
        else
        {
            Report(UnknownColumn, ExpressionMessages.PGDT2012(name, table));
        }
    }

    private void ResolveCollation(CollateClause collate)
    {
        if (ResolveCollation(NameOf(collate.Collname).ToString()) is { } collation)
        {
            Replace(collate.Collname, QualifiedName.Parse(collation));
        }
    }

    private void ResolveRelation(A_Const constant)
    {
        if (!QualifiedName.TryParse(constant.Sval.Sval, out var name))
        {
            return;
        }

        if (context.Find(name, TableKind.RelationScope) is [var relation, ..])
        {
            // A sequence that a column implies is not in the scripts, but it is in the Model.
            context.AddDependency(element.Id, relation, location: element.Origin);
            constant.Sval.Sval = relation.Name.ToString();
        }
        else if (_catalog.ResolveRelation(name, context.Options.SearchPath) is var answer && answer.IsFound)
        {
            constant.Sval.Sval = answer.Items[0].Name.ToString();
        }
        else if (answer.IsAbsent)
        {
            Report(UnknownRelation, ExpressionMessages.PGDT2014(name));
        }
    }

    private void Report(DiagnosticDescriptor descriptor, Core.Messages.Message message) => context.Diagnostics.Add(new(descriptor, element.Origin, message));

    private static QualifiedName NameOf(IEnumerable<Node> parts) => new([.. parts.Select(part => part.String.Sval)]);

    private static void Replace(Google.Protobuf.Collections.RepeatedField<Node> parts, QualifiedName name)
    {
        parts.Clear();
        parts.AddRange(name.Parts.Select(part => new Node { String = new() { Sval = part } }));
    }
}
