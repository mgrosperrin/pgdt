using System.Collections;
using System.Collections.Immutable;
using Google.Protobuf;
using Google.Protobuf.Collections;
using PGDT.Catalogs;
using PGDT.Comparison.Normalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Elements.Queries;
using PGDT.Elements.Routines;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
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
/// <param name="valueType">In the check of a domain, the type of <c>VALUE</c>.</param>
/// <param name="query">For what is inside a query, what the names of its columns mean.</param>
/// <param name="body">For what is inside the body of a function, how it differs from the rest of the project.</param>
internal sealed class ExpressionResolver(
    ElementBuilder element, ElementId? table, ResolutionContext context, bool mustBeImmutable = false, string? valueType = null, QueryAnalysis? query = null, BodySource? body = null)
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

    // Two domains can be on each other in a script. Something else reports it.
    private const int MaximumDepth = 100;

    // Their argument is the name of a sequence, even without a cast.
    private static readonly ImmutableHashSet<string> SequenceFunctions = ["nextval", "currval", "setval"];

    /// <summary>PGDT2032: a type that no value can have.</summary>
    public static readonly DiagnosticDescriptor PseudoType = new("PGDT2032", DiagnosticSeverity.Error);

    /// <summary>PGDT2033: a column in the check of a domain.</summary>
    public static readonly DiagnosticDescriptor ColumnInDomain = new("PGDT2033", DiagnosticSeverity.Error);

    /// <summary>PGDT2034: a text that is not a value of an enumeration.</summary>
    public static readonly DiagnosticDescriptor UnknownLabel = new("PGDT2034", DiagnosticSeverity.Error);

    /// <summary>How the check of a domain calls the value that it checks.</summary>
    public const string Value = "value";

    private readonly ImmutableArray<string> _searchPath = body?.SearchPath ?? context.Options.SearchPath;
    private readonly ProjectCatalog _catalog = new(element, context);
    private Func<int, SourceLocation?>? _locate = body?.Locate;
    private readonly CallTypes _calls = query?.Calls ?? new(new ProjectCatalog(element, context), body?.SearchPath ?? context.Options.SearchPath, column => valueType is not null && IsValue(column) ? valueType : FindType(column, table, context));

    /// <summary>The expression with complete names.</summary>
    /// <param name="sql">The expression.</param>
    /// <param name="locate">The place of a node of the expression in the script, when it is known.</param>
    public string Resolve(string sql, Func<int, SourceLocation?>? locate)
    {
        var before = _locate;
        _locate = locate;
        try
        {
            return Resolve(sql);
        }
        finally
        {
            _locate = before;
        }
    }

    /// <summary>The expression with complete names. Its problems are at the name of the element.</summary>
    public string Resolve(string sql)
    {
        if (SqlTree.ParseNode(sql) is not { } node)
        {
            return sql;
        }

        if (node is SelectStmt)
        {
            Report(QueryInside, ExpressionMessages.PGDT2024(element.Id), -1);
            return sql;
        }

        // The root can be a type or a constant, which has no parent to hold it. An expression can become another one.
        var root = node is A_Expr expression ? new Node { AExpr = expression } : node;
        Visit(root);
        return PostgresSqlParser.Instance.Deparse(root is Node holder ? holder.Unwrap()! : root);
    }

    /// <summary>Gives complete names to a whole query, except to its columns.</summary>
    public void Resolve(IMessage statement)
    {
        foreach (var (value, type) in query!.Assigned)
        {
            CheckLabel(value, type);
        }

        Visit(statement);
    }

    private void CheckLabel(Node? value, string type) => CheckLabel(value, Find(type)?.Name);

    /// <summary>A default value with complete names.</summary>
    /// <param name="sql">The expression.</param>
    /// <param name="type">The type that it is for.</param>
    /// <param name="locate">The place of a node of the expression in the script, when it is known.</param>
    public string ResolveDefault(string sql, string type, Func<int, SourceLocation?>? locate = null)
    {
        if (SqlTree.ParseNode(sql) is A_Const constant)
        {
            CheckLabel(new Node { AConst = constant }, Find(type)?.Name, locate);
        }

        return Resolve(sql, locate);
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

    /// <summary>The type of stored values, with a complete name.</summary>
    public string ResolveStoredType(string type)
    {
        var resolved = ResolveType(type);
        if (Find(resolved) is { Kind: CatalogTypeKind.Pseudo })
        {
            Report(PseudoType, ExpressionMessages.PGDT2032(resolved), -1);
        }
        else if (FindOwner(resolved) is { } owner && (owner.Id.Equals(element.Id) || owner.Id.Equals(context.Parent?.Id)))
        {
            // It does not exist yet when PostgreSQL reads the statement.
            Report(UnknownType, ExpressionMessages.PGDT2010(NameOf(TypeNames.Parse(type)!.Names)), -1);
        }

        return resolved;
    }

    /// <summary>Whether a type is a domain, whatever defines it.</summary>
    public bool IsDomain(string type) => Find(type) is { Kind: CatalogTypeKind.Domain };

    /// <summary>The element of the project that defines a type, or <see langword="null"/>.</summary>
    public Element? FindOwner(string type) => Find(type) is { } found ? _catalog.FindOwner(found.Name) : null;

    /// <summary>The name in a type, without its length.</summary>
    public static QualifiedName TypeNameOf(string type) => SqlTree.ParseNode($"NULL::{type}") is TypeCast { TypeName: { } name }
        ? name.ArrayBounds.Count == 0 ? NameOf(name.Names) : new([.. NameOf(name.Names).Parts[..^1], "_" + name.Names[^1].String.Sval])
        : new(type);

    /// <summary>Reports a collation on a type that is not a text.</summary>
    public void CheckCollation(string type)
    {
        // A domain has the collation of its type, and an array the one of its elements.
        var found = FindItem(type);
        for (var steps = 0; steps < MaximumDepth && found is { Kind: CatalogTypeKind.Domain, Base: { } next }; steps++)
        {
            found = FindItem(next);
        }

        // The category S has the types of texts. An extension can have others.
        if (found is { Kind: CatalogTypeKind.Enum or CatalogTypeKind.Composite or CatalogTypeKind.Range or CatalogTypeKind.Multirange }
            || (found is { Category: not 'S', Element: null, Kind: CatalogTypeKind.Base } && found.Name.Parts[0] == CatalogPack.SystemSchema))
        {
            Report(NoCollation, ExpressionMessages.PGDT2017(type), -1);
        }
    }

    /// <summary>The complete name of a collation, or <see langword="null"/> for the one that the type already has.</summary>
    /// <param name="collation">The name as written.</param>
    /// <param name="type">The type of the column.</param>
    public string? ResolveCollation(string collation, string type)
    {
        var found = FindCollation(collation);
        return found.Equals(CollationOf(type)) ? null : found.ToString();
    }

    /// <summary>The collation of a type, when nothing else is said.</summary>
    public QualifiedName CollationOf(string type)
    {
        var found = FindItem(type);
        for (var steps = 0; steps < MaximumDepth && found is { Kind: CatalogTypeKind.Domain }; steps++)
        {
            if (_catalog.FindOwner(found.Name) is { } domain && domain.Id.Kind == DomainKind.KindId && domain.Get(DomainKind.Collation) is { } collation)
            {
                return FindCollation(collation);
            }

            found = found.Base is { } next ? FindItem(next) : null;
        }

        return new(CatalogPack.SystemSchema, found?.Name is { Parts: [CatalogPack.SystemSchema, "name"] } ? "C" : "default");
    }

    private CatalogType? FindItem(string type) => Find(type) is { } found ? FindItem(found.Name) : null;

    /// <summary>A type, or that of the elements of an array.</summary>
    private CatalogType? FindItem(QualifiedName type) =>
        _catalog.FindTypes(type).Items.FirstOrDefault() is { Kind: CatalogTypeKind.Array, Element: { } element } ? _catalog.FindTypes(element).Items.FirstOrDefault() : _catalog.FindTypes(type).Items.FirstOrDefault();

    private CatalogType? Find(string type) => TypeNames.Parse(type) is { } name && _calls.Resolve(name) is { } resolved ? _catalog.FindTypes(resolved).Items.FirstOrDefault() : null;

    /// <summary>The complete name of a collation.</summary>
    /// <param name="collation">The name as written.</param>
    /// <param name="location">The location of the node that has it.</param>
    public QualifiedName FindCollation(string collation, int location = -1)
    {
        var name = QualifiedName.Parse(collation);
        var answer = _catalog.ResolveName(CatalogNameKind.Collation, name, _searchPath);
        if (answer.IsAbsent)
        {
            Report(UnknownCollation, ExpressionMessages.PGDT2013(name), location);
        }

        if (answer.IsFound && _catalog.FindOwner(CatalogNameKind.Collation, answer.Items[0]) is { } owner)
        {
            context.AddDependency(element.Id, owner.Id, location: element.Origin);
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
            case ColumnRef when query is not null:
                return;
            case ColumnRef column:
                Resolve(column);
                return;
            case CallStmt { Funccall: { } call }:
                Resolve(call, CatalogRoutineKind.Procedure);
                foreach (var argument in call.Args)
                {
                    Visit(argument);
                }

                return;
            case FuncCall function:
                Resolve(function);
                break;
            case A_Expr expression:
                CheckLabels(expression);
                ResolveOperator(expression);
                break;
            case CollateClause collate:
                ResolveCollation(collate);
                break;
            case CaseExpr { Arg: { } compared } choice:
                foreach (var when in choice.Args)
                {
                    var comparison = new A_Expr { Kind = A_Expr_Kind.AexprNullif, Lexpr = compared, Rexpr = when.CaseWhen.Expr, Location = when.CaseWhen.Location };
                    comparison.Name.Add(new Node { String = new() { Sval = "=" } });
                    CheckLabels(comparison);
                    ResolveOperator(comparison);
                }

                break;
            case RangeVar relation when query is not null:
                Resolve(relation);
                return;
            case SubLink inside when query is null:
                Report(QueryInside, ExpressionMessages.PGDT2024(element.Id), inside.Location);
                return;
            case TypeCast conversion when mustBeImmutable && _calls.VolatilityOf(conversion) is not (null or CatalogVolatility.Immutable):
                Report(NotImmutable, ExpressionMessages.PGDT2025(PostgresSqlParser.Instance.Deparse(conversion)), conversion.Location);
                break;
            case SQLValueFunction value when mustBeImmutable:
                Report(NotImmutable, ExpressionMessages.PGDT2025(PostgresSqlParser.Instance.Deparse(value)), value.Location);
                break;
            case TypeCast { Arg.AConst: { ValCase: A_Const.ValOneofCase.Sval } constant } cast when cast.TypeName.Names[^1].String.Sval == "regclass" && cast.TypeName.ArrayBounds.Count == 0:
                ResolveRelation(constant);
                break;
            case TypeCast { Arg.AConst: { ValCase: A_Const.ValOneofCase.Sval } constant } cast when cast.TypeName.Names[^1].String.Sval is "regproc" or "regprocedure" && cast.TypeName.ArrayBounds.Count == 0:
                ResolveRoutine(constant);
                break;
            case TypeCast { Arg.AConst: { ValCase: A_Const.ValOneofCase.Sval } constant } cast when cast.TypeName.Names[^1].String.Sval == "regtype" && cast.TypeName.ArrayBounds.Count == 0:
                if (TypeNames.Parse(constant.Sval.Sval) is { } written)
                {
                    written.Location = constant.Location;
                    Resolve(written);
                    constant.Sval.Sval = CallTypes.IsOwn(NameOf(written.Names)) ? SqlTree.NameOf(written) : constant.Sval.Sval;
                }

                break;
            case TypeCast { TypeName.ArrayBounds.Count: > 0 } cast:
                var item = cast.TypeName.Clone();
                item.ArrayBounds.Clear();
                foreach (var label in Labels.InArray(cast.Arg))
                {
                    CheckLabel(label, _calls.Resolve(item));
                }

                break;
            case TypeCast { Arg: { AConst: not null } label } cast:
                CheckLabel(label, _calls.Resolve(cast.TypeName));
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
                    foreach (var child in list.OfType<IMessage>())
                    {
                        Visit(child);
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
        var answer = _catalog.ResolveType(name, _searchPath);
        _catalog.Use(answer);
        if (answer.IsFound)
        {
            var found = answer.Items[0];
            if (_catalog.FindOwner(found.Name) is { } owner)
            {
                context.AddDependency(element.Id, owner.Id, location: element.Origin);
            }

            // Nobody writes _color for color[], but PostgreSQL accepts it.
            if (found is { Kind: CatalogTypeKind.Array, Element: { } item } && CallTypes.IsOwn(item))
            {
                Replace(type.Names, item);
                type.ArrayBounds.Clear();
                type.ArrayBounds.Add(new Node { Integer = new() { Ival = -1 } });
                return;
            }

            Replace(type.Names, found.Name);
        }
        else if (answer.IsAbsent)
        {
            Report(UnknownType, ExpressionMessages.PGDT2010(name), type.Location);
        }
    }

    private void Resolve(FuncCall function, CatalogRoutineKind? kind = null)
    {
        if (query is not null && function is { Funcname: [.., { String.Sval: "unnest" }], Args.Count: > 1 })
        {
            // Only after FROM: one call for each array, side by side.
            foreach (var argument in function.Args)
            {
                Resolve(new FuncCall { Funcname = { function.Funcname }, Args = { argument }, Location = function.Location });
            }

            return;
        }

        var name = NameOf(function.Funcname);

        // EXTRACT and the like are not names that a script can hide.
        if (function.Funcformat == CoercionForm.CoerceSqlSyntax)
        {
            CheckImmutable(name, _catalog.ResolveRoutines(name, _searchPath, function.Args.Count), function);
            return;
        }

        if (SequenceFunctions.Contains(name.Name) && function.Args is [{ AConst: { ValCase: A_Const.ValOneofCase.Sval } sequence }, ..])
        {
            ResolveRelation(sequence);
        }

        var answer = _catalog.ResolveRoutines(name, _searchPath, CallTypes.CountOf(function));
        if (answer.IsFound)
        {
            // One name can be the one of a function and of a procedure.
            answer = answer with { Items = [.. answer.Items.Where(item => (item.Kind == CatalogRoutineKind.Procedure) == (kind == CatalogRoutineKind.Procedure))] };
        }

        if (answer.IsFound)
        {
            var routine = Choose(answer.Items, function);
            Replace(function.Funcname, routine.Name);
            _catalog.Use(_catalog.FindRoutines(routine.Name));
            AddDependencies(answer.Items, function);
            if (routine.Returns is { } returned && _catalog.FindOwner(returned) is { } range)
            {
                // The function comes with the range.
                context.AddDependency(element.Id, range.Id, location: element.Origin);
            }

            if (query is null && answer.Items.All(item => item.Kind is CatalogRoutineKind.Aggregate or CatalogRoutineKind.Window))
            {
                Report(AggregateInside, ExpressionMessages.PGDT2031(name), function.Location);
            }
            else
            {
                CheckImmutable(name, answer, function);
            }
        }
        else if (answer.IsAbsent)
        {
            Report(UnknownFunction, ExpressionMessages.PGDT2011(name, function.Args.Count), function.Location);
        }
        else
        {
            _catalog.Use(answer);
        }
    }

    /// <summary>
    /// The function of the project that a call means. When only PostgreSQL can tell which one it is, all of those that it can
    /// be come first, but nothing says that they are needed.
    /// </summary>
    private void AddDependencies(ImmutableArray<CatalogRoutine> candidates, FuncCall function)
    {
        ImmutableArray<Element> own = [.. candidates.Select(_catalog.FindOwner).OfType<Element>()];
        if (own.IsEmpty)
        {
            return;
        }

        var chosen = candidates is [var only] ? only : _calls.Choose(candidates, function.Args);
        if (chosen is not null)
        {
            CheckLabels(chosen, function.Args);
            if (_catalog.FindOwner(chosen) is { } owner)
            {
                context.AddDependency(element.Id, owner.Id, location: element.Origin);
            }

            return;
        }

        foreach (var possible in own)
        {
            context.AddDependency(element.Id, possible.Id, DependencyKind.Soft, location: element.Origin);
        }
    }

    private void CheckImmutable(QualifiedName name, CatalogAnswer<CatalogRoutine> answer, FuncCall function)
    {
        // When one of them would do, only the types of the arguments can tell. PostgreSQL replaces some functions by what they do.
        if (mustBeImmutable && answer is { IsFound: true, IsComplete: true } && !InlinedFunctions.Contains(name.Name)
            && (_calls.Choose(answer.Items, function.Args) is { } chosen ? [chosen] : answer.Items).All(routine => routine.Volatility != CatalogVolatility.Immutable && !IsReplaced(routine)))
        {
            Report(NotImmutable, ExpressionMessages.PGDT2025(name), function.Location);
        }
    }

    /// <summary>PostgreSQL replaces a function in SQL by its text when it can, so it does not matter what the function says about itself.</summary>
    private bool IsReplaced(CatalogRoutine routine) => _catalog.FindOwner(routine) is { } owner && owner.Get(RoutineDefinition.Language) == "sql";

    private void CheckImmutable(A_Expr expression)
    {
        if (!mustBeImmutable)
        {
            return;
        }

        var (name, pairs) = Operands.ComparisonsOf(expression);
        var candidates = _catalog.ResolveOperators(name, _searchPath).Items;
        if (pairs.Any(pair => _calls.VolatilityOf(candidates, pair.Left, Operands.TypeOf(expression, pair.Right, _calls)) is not (null or CatalogVolatility.Immutable)))
        {
            Report(NotImmutable, ExpressionMessages.PGDT2025(PostgresSqlParser.Instance.Deparse(expression)), expression.Location);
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
        var answer = _catalog.ResolveOperators(NameOf(expression.Name), _searchPath);
        if (!answer.IsFound || answer.Items.All(item => !CallTypes.IsOwn(item.Name)))
        {
            _catalog.Use(answer);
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
            _catalog.Use(_catalog.FindOperators(name));
            return;
        }

        Report(HiddenOperator, ExpressionMessages.PGDT2030(names.First(CallTypes.IsOwn)), expression.Location);
    }

    /// <summary>A text for an argument that is an enumeration.</summary>
    private void CheckLabels(CatalogRoutine routine, RepeatedField<Node> values)
    {
        ImmutableArray<CatalogArgument> arguments = [.. routine.CallArguments];
        for (var index = 0; index < values.Count; index++)
        {
            var named = values[index].NamedArgExpr;
            var argument = named is null ? arguments.ElementAtOrDefault(index) : arguments.FirstOrDefault(item => item.Name == named.Name);
            if (argument is { Mode: not CatalogArgumentMode.Variadic })
            {
                CheckLabel(named?.Arg ?? values[index], argument.Type);
            }
        }
    }

    /// <summary>A text next to a value of an enumeration is one too.</summary>
    private void CheckLabels(A_Expr expression)
    {
        foreach (var (left, right) in Operands.ComparisonsOf(expression).Pairs)
        {
            CheckLabel(left, Operands.TypeOf(expression, right, _calls));
            if (expression.Kind is not (A_Expr_Kind.AexprOpAny or A_Expr_Kind.AexprOpAll))
            {
                CheckLabel(right, _calls.TypeOf(left));
            }
        }
    }

    private void CheckLabel(Node? value, QualifiedName? type, Func<int, SourceLocation?>? locate = null)
    {
        if (value?.AConst is { Isnull: false, Sval.Sval: { } label } && type is not null
            && _catalog.FindTypes(_calls.BaseOf(type)).Items is [{ Kind: CatalogTypeKind.Enum } found, ..] && _catalog.FindOwner(found.Name) is { } owner && owner.Id.Kind == EnumKind.KindId && !owner.Get(EnumKind.Labels).Contains(label))
        {
            Report(UnknownLabel, ExpressionMessages.PGDT2034(owner.Id, SqlLiteral.Quote(label)), value.AConst.Location, locate);
        }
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
        var answer = _catalog.ResolveOperators(name, _searchPath);
        var type = SqlTree.ParseNode($"ROW({key})") is RowExpr { Args: [var only] } ? _calls.TypeOf(only) : null;
        if (!answer.IsFound)
        {
            return name;
        }

        var found = Choose(answer.Items, type, type, isUnary: false);
        _catalog.Use(_catalog.FindOperators(found));
        return found;
    }

    /// <summary>The type of a column of the table, as the script writes it.</summary>
    private static string? FindType(ColumnRef column, ElementId? table, ResolutionContext context) => table is not null && column.Fields.All(field => field.String is not null)
        ? context.Symbols.Find(ColumnKind.IdOf(table.Name, column.Fields[^1].String.Sval))?.Get(ColumnKind.Type) : null;

    private void Resolve(ColumnRef column)
    {
        if (valueType is not null)
        {
            if (!IsValue(column))
            {
                Report(ColumnInDomain, ExpressionMessages.PGDT2033(NameOf(column.Fields.Where(field => field.String is not null))), column.Location);
            }

            return;
        }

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
                Report(GeneratedFromGenerated, ExpressionMessages.PGDT2016(element.Id, found.Id), column.Location);
            }
            else if (!found.Id.Equals(element.Id))
            {
                // PostgreSQL drops a check or an index with its columns, but not a generated column.
                context.AddDependency(element.Id, found.Id, element.Id.Kind != ColumnKind.KindId ? DependencyKind.Automatic : DependencyKind.Normal, location: element.Origin);

                // PostgreSQL keeps constants of this type in the expression: a new version of the type needs a new expression.
                if (found.Get(ColumnKind.Type) is { } type && FindOwner(type) is { } owner && !owner.Id.Equals(table))
                {
                    context.AddDependency(element.Id, owner.Id, location: element.Origin);
                }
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
            Report(ColumnInDefault, ExpressionMessages.PGDT2015(name), column.Location);
        }
        else
        {
            Report(UnknownColumn, ExpressionMessages.PGDT2012(name, table), column.Location);
        }
    }

    private void Resolve(RangeVar relation)
    {
        // The names of WITH have no schema.
        if (query!.Items.GetValueOrDefault(relation)?.Relation is { } found)
        {
            relation.Schemaname = found.Name.Qualifier!.Name;
            _catalog.Use(_catalog.FindRelations(found.Name));
        }
    }

    private void ResolveCollation(CollateClause collate)
    {
        if (FindCollation(NameOf(collate.Collname).ToString(), collate.Location) is var collation && collation is not { Parts: [CatalogPack.SystemSchema, "default"] })
        {
            Replace(collate.Collname, collation);
        }
    }

    private void ResolveRelation(A_Const constant)
    {
        if (!QualifiedName.TryParse(constant.Sval.Sval, out var name))
        {
            return;
        }

        if (ProjectOptions.GetCandidates(name, _searchPath).SelectMany(candidate => context.Symbols.Find(TableKind.RelationScope, candidate)).FirstOrDefault() is { } relation)
        {
            // A sequence that a column implies is not in the scripts, but it is in the Model.
            context.AddDependency(element.Id, relation, location: element.Origin);
            constant.Sval.Sval = relation.Name.ToString();
        }
        else if (_catalog.ResolveRelation(name, _searchPath) is var answer && answer.IsFound)
        {
            constant.Sval.Sval = answer.Items[0].Name.ToString();
        }
        else if (answer.IsAbsent)
        {
            Report(UnknownRelation, ExpressionMessages.PGDT2014(name), constant.Location);
        }
    }

    /// <summary><c>'f'::regproc</c> or <c>'f(integer)'::regprocedure</c>. The types stay as they are.</summary>
    private void ResolveRoutine(A_Const constant)
    {
        var text = constant.Sval.Sval;
        var end = text.IndexOf('(', StringComparison.Ordinal) is >= 0 and var start ? start : text.Length;
        if (!QualifiedName.TryParse(text[..end], out var name) || _catalog.ResolveRoutines(name, _searchPath) is not { IsFound: true } answer || !CallTypes.IsOwn(answer.Items[0].Name))
        {
            return;
        }

        constant.Sval.Sval = answer.Items[0].Name + text[end..];
        ImmutableArray<Element> own = [.. answer.Items.Select(_catalog.FindOwner).OfType<Element>()];
        foreach (var routine in own)
        {
            context.AddDependency(element.Id, routine.Id, own.Length == 1 ? DependencyKind.Normal : DependencyKind.Soft, location: element.Origin);
        }
    }

    private static bool IsValue(ColumnRef column) => column.Fields is [{ String.Sval: Value }];

    private void Report(DiagnosticDescriptor descriptor, Core.Messages.Message message, int location, Func<int, SourceLocation?>? locate = null) =>
        context.Diagnostics.Add(new(descriptor, (locate ?? _locate)?.Invoke(location) ?? element.Origin, message));

    private static QualifiedName NameOf(IEnumerable<Node> parts) => new([.. parts.Select(part => part.String.Sval)]);

    private static void Replace(Google.Protobuf.Collections.RepeatedField<Node> parts, QualifiedName name)
    {
        parts.Clear();
        parts.AddRange(name.Parts.Select(part => new Node { String = new() { Sval = part } }));
    }
}
