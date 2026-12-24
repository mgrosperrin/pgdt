using System.Collections;
using System.Collections.Immutable;
using Google.Protobuf;
using PGDT.Catalogs;
using PGDT.Comparison.Normalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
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
internal sealed class ExpressionResolver(ElementBuilder element, ElementId? table, ResolutionContext context)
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

    /// <summary>PGDT2024: a query inside an expression that PostgreSQL computes for one row.</summary>
    public static readonly DiagnosticDescriptor QueryInside = new("PGDT2024", DiagnosticSeverity.Error);

    // Their argument is the name of a sequence, even without a cast.
    private static readonly ImmutableHashSet<string> SequenceFunctions = ["nextval", "currval", "setval"];

    private readonly ICatalog _catalog = context.Services.Get<ICatalog>();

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
        var name = QualifiedName.Parse(collation);
        var answer = _catalog.ResolveName(CatalogNameKind.Collation, name, context.Options.SearchPath);
        if (answer.IsAbsent)
        {
            Report(UnknownCollation, ExpressionMessages.PGDT2013(name));
        }

        var found = answer.IsFound ? answer.Items[0] : name;
        return found is { Parts: [CatalogPack.SystemSchema, "default"] } ? null : found.ToString();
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
            case Node { AExpr: { Kind: A_Expr_Kind.AexprBetween or A_Expr_Kind.AexprNotBetween } between } wrapper when OwnTypeOf(between.Lexpr) is not null:
                wrapper.BoolExpr = SplitBetween(between);
                Visit(wrapper.BoolExpr);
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
            case SubLink:
                Report(QueryInside, ExpressionMessages.PGDT2024(element.Id));
                return;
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
        // EXTRACT and the like are not names that a script can hide.
        if (function.Funcformat == CoercionForm.CoerceSqlSyntax)
        {
            return;
        }

        var name = NameOf(function.Funcname);
        if (SequenceFunctions.Contains(name.Name) && function.Args is [{ AConst: { ValCase: A_Const.ValOneofCase.Sval } sequence }, ..])
        {
            ResolveRelation(sequence);
        }

        var answer = _catalog.ResolveRoutines(name, context.Options.SearchPath, function.Args.Count);
        if (answer.IsFound)
        {
            // An extension can have a version of a function of PostgreSQL for its own type.
            ImmutableArray<QualifiedName?> types = [.. function.Args.Select(OwnTypeOf)];
            var own = types.Any(type => type is not null)
                ? answer.Items.FirstOrDefault(item => item.CallArguments.Zip(types).Any(pair => pair.Second is not null && pair.Second.Equals(pair.First.Type)))
                : null;
            Replace(function.Funcname, (own ?? answer.Items[0]).Name);
        }
        else if (answer.IsAbsent)
        {
            Report(UnknownFunction, ExpressionMessages.PGDT2011(name, function.Args.Count));
        }
    }

    private void ResolveOperator(A_Expr expression)
    {
        // PostgreSQL finds its own operators without a schema, and writes OPERATOR(app.+) for others.
        var answer = _catalog.ResolveOperators(NameOf(expression.Name), context.Options.SearchPath);
        if (!answer.IsFound)
        {
            return;
        }

        if (answer.Items.All(item => item.Name.Parts[0] != CatalogPack.SystemSchema))
        {
            Replace(expression.Name, answer.Items[0].Name);
            return;
        }

        // An extension can have = for its own type. Nothing else in the statement says so once the names have a schema,
        // and PostgreSQL would then compare two texts.
        var (left, right) = (OwnTypeOf(expression.Lexpr), OwnTypeOf(expression.Rexpr));
        if ((left ?? right) is { } type && answer.Items.FirstOrDefault(item => item.Name.Parts[0] != CatalogPack.SystemSchema
            && ((left is not null && left.Equals(item.Left)) || (right is not null && right.Equals(item.Right)))) is { } own)
        {
            Use(expression, own.Name, type);
        }
    }

    /// <summary>Writes BETWEEN with its two operators, which can then have a schema.</summary>
    private static BoolExpr SplitBetween(A_Expr between)
    {
        var isInside = between.Kind == A_Expr_Kind.AexprBetween;
        var result = new BoolExpr { Boolop = isInside ? BoolExprType.AndExpr : BoolExprType.OrExpr };
        foreach (var (index, bound) in between.Rexpr.List.Items.Index())
        {
            var symbol = (isInside, index) switch { (true, 0) => ">=", (true, _) => "<=", (false, 0) => "<", _ => ">" };
            var comparison = new A_Expr { Kind = A_Expr_Kind.AexprOp, Lexpr = between.Lexpr.Clone(), Rexpr = bound.Clone() };
            comparison.Name.Add(new Node { String = new() { Sval = symbol } });
            result.Args.Add(new Node { AExpr = comparison });
        }

        return result;
    }

    /// <summary>Uses an operator with a schema, which only the simple forms can have.</summary>
    private static void Use(A_Expr expression, QualifiedName name, QualifiedName type)
    {
        switch (expression.Kind)
        {
            case A_Expr_Kind.AexprOp or A_Expr_Kind.AexprOpAny or A_Expr_Kind.AexprOpAll:
                Replace(expression.Name, name);
                break;
            case A_Expr_Kind.AexprLike or A_Expr_Kind.AexprIlike:
                expression.Kind = A_Expr_Kind.AexprOp;
                Replace(expression.Name, name);
                break;
            case A_Expr_Kind.AexprIn when expression.Rexpr.List.Items.All(item => item.AConst is not null):
                var isEqual = expression.Name[^1].String.Sval == "=";
                Replace(expression.Name, name);
                if (expression.Rexpr.List.Items is [var only])
                {
                    expression.Kind = A_Expr_Kind.AexprOp;
                    expression.Rexpr = only;
                    break;
                }

                expression.Kind = isEqual ? A_Expr_Kind.AexprOpAny : A_Expr_Kind.AexprOpAll;
                var array = new A_ArrayExpr();
                array.Elements.AddRange(expression.Rexpr.List.Items.Select(item => new Node { TypeCast = new() { Arg = item, TypeName = NewType(type) } }));
                expression.Rexpr = new() { AArrayExpr = array };
                break;
        }

        static TypeName NewType(QualifiedName type)
        {
            var result = new TypeName { Typemod = -1 };
            Replace(result.Names, type);
            return result;
        }
    }

    /// <summary>The type of an expression when it is certain and not one of PostgreSQL.</summary>
    private QualifiedName? OwnTypeOf(Node? node)
    {
        var type = node switch
        {
            { ColumnRef: { } column } when table is not null && column.Fields.All(field => field.String is not null) =>
                context.Symbols.Find(ColumnKind.IdOf(table.Name, column.Fields[^1].String.Sval))?.Get(ColumnKind.Type) is { } written ? TypeNameOf(written) : null,
            { TypeCast.TypeName: { ArrayBounds.Count: 0 } name } => NameOf(name.Names),
            { CollateClause.Arg: { } collated } => OwnTypeOf(collated),
            { FuncCall: { } function } when _catalog.ResolveRoutines(NameOf(function.Funcname), context.Options.SearchPath, function.Args.Count) is { IsFound: true } found
                && found.Items.Select(item => item.Returns).Distinct().ToList() is [var only] => only,
            _ => null,
        };
        return type is not null && _catalog.ResolveType(type, context.Options.SearchPath) is { IsFound: true } answer && answer.Items[0].Name is { } result
            && result.Parts[0] != CatalogPack.SystemSchema ? result : null;
    }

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
                // PostgreSQL drops a check with its columns, but not a generated column.
                context.AddDependency(element.Id, found.Id, element.Id.Kind == ConstraintKind.KindId ? DependencyKind.Automatic : DependencyKind.Normal, location: element.Origin);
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
