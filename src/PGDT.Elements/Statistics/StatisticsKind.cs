using System.Collections.Immutable;
using PGDT.Comparison.Normalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Indexes;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
using PGDT.Elements.Views;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Elements.Statistics;

/// <summary>
/// Extended statistics: what PostgreSQL learns about several columns of a table together. They have a schema and a name of
/// their own, and can be in another schema than the table.
/// </summary>
public sealed class StatisticsKind : DefinedObjectKind, IReferenceResolver, IPropertyComparer, INameRewriter
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "statistics";

    private const int MaximumCount = 8;

    /// <summary>The table or the materialized view.</summary>
    public static readonly ElementProperty<ElementId?> Table = ElementProperty.Reference("table", StatisticsMessages.StatisticsPropertyTable());

    /// <summary>What PostgreSQL computes, in alphabetical order: <c>dependencies</c>, <c>mcv</c>, <c>ndistinct</c>; empty: all of them.</summary>
    public static readonly ElementProperty<ImmutableArray<string>> Kinds = ElementProperty.TextList("kinds", StatisticsMessages.StatisticsPropertyKinds());

    /// <summary>The columns, in the order of their names: PostgreSQL gives no meaning to another one.</summary>
    public static readonly ElementProperty<ImmutableArray<ElementId>> Columns = ElementProperty.ReferenceList("columns", StatisticsMessages.StatisticsPropertyColumns());

    /// <summary>The expressions, in SQL.</summary>
    public static readonly ElementProperty<ImmutableArray<string>> Expressions = ElementProperty.TextList("expressions", StatisticsMessages.StatisticsPropertyExpressions());

    /// <summary>The number after <c>SET STATISTICS</c>, or <see langword="null"/>.</summary>
    public static readonly ElementProperty<long?> Target = ElementProperty.Number("target", StatisticsMessages.StatisticsPropertyTarget());

    /// <summary>The name of the table, until it is resolved.</summary>
    internal static readonly ElementProperty<string?> WrittenTable = ElementProperty.Text("writtenTable", StatisticsMessages.StatisticsPropertyTable(), PropertyComparison.NotCompared);

    private static readonly ImmutableArray<string> AllKinds = ["dependencies", "mcv", "ndistinct"];

    /// <inheritdoc />
    public override string Id => KindId;

    /// <inheritdoc />
    public override Message DisplayName => StatisticsMessages.StatisticsDisplayName();

    /// <inheritdoc />
    public override ImmutableArray<ElementProperty> Properties => [Table, Kinds, Columns, Expressions, Target, WrittenTable, ScriptPlaces.Property];

    /// <inheritdoc />
    public override string DocumentationPage => "objects/statistics.md";

    /// <inheritdoc />
    public override ImmutableArray<StatementShape> Statements =>
        [StatementShape.Of<CreateStatsStmt>(), StatementShape.Of<AlterStatsStmt>(), StatementShape.Of<CommentStmt>(ObjectType.ObjectStatisticExt)];

    /// <inheritdoc />
    protected override string Statement => "STATISTICS";

    /// <inheritdoc />
    public override ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(StatisticsKind), "statistics.sql", (row, context) =>
        {
            if (PostgresSqlParser.Instance.ParseScript(SourceText.From(row.GetString(7))).Statements is not [{ Statement: CreateStatsStmt definition }])
            {
                return;
            }

            var table = new QualifiedName(row.GetString(4), row.GetString(5));
            var statistics = context.Define(new(KindId, new(row.GetString(2), row.GetString(3))), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)));
            Read(statistics, table, definition);
            statistics.Set(Table, row.GetBoolean(6) ? new(MaterializedViewKind.KindId, table) : TableKind.IdOf(table)).Set(WrittenTable, null)
                .Set(Target, row.IsDBNull(8) ? null : row.GetInt32(8))
                .Comment = row.IsDBNull(9) ? null : row.GetString(9);
        }),
    ];

    // PostgreSQL lowers what is above, with a warning.
    private const int MaximumTarget = 10000;

    private static void Read(ElementBuilder statistics, QualifiedName table, CreateStatsStmt create)
    {
        var elements = create.Exprs.Select(node => node.StatsElem).ToList();
        ImmutableArray<string> kinds = [.. create.StatTypes.Select(node => node.String.Sval).Distinct().Order(StringComparer.Ordinal)];
        statistics.Set(WrittenTable, table.ToString())
            .Set(Kinds, kinds.SequenceEqual(AllKinds) ? [] : kinds)
            .Set(Columns, InOrder(elements.Where(item => item.Expr is null).Select(item => ColumnKind.IdOf(table, item.Name))))
            .Set(Expressions, [.. elements.Where(item => item.Expr is not null).Select(item => PostgresSqlParser.Instance.Deparse(item.Expr.Unwrap()!))]);
    }

    private static ImmutableArray<ElementId> InOrder(IEnumerable<ElementId> columns) => [.. columns.OrderBy(column => column.Name.Name, StringComparer.Ordinal)];

    /// <inheritdoc />
    protected override void BindDefinition(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var span = statement.GetNameSpanAfter("STATISTICS");
        if (statement.Statement is AlterStatsStmt alter)
        {
            var target = alter.Stxstattarget?.Integer?.Ival ?? 0;
            context.Supplement(new(KindId, new([.. alter.Defnames.Select(part => part.String.Sval)])), span).Set(Target, alter.Stxstattarget is null || target < 0 ? null : Math.Min(target, MaximumTarget));
            return;
        }

        var create = (CreateStatsStmt)statement.Statement;
        if (create.Defnames.Count == 0)
        {
            UnsupportedClause.Report("CREATE STATISTICS ON", statement.Span.Start, statement, context);
            return;
        }

        if (create.Relations is not [{ RangeVar: { } relation }])
        {
            UnsupportedClause.Report("JOIN", statement.Span.Start, statement, context);
            return;
        }

        var statistics = context.Define(new(KindId, context.QualifyNew(create.Defnames.Count > 1 ? create.Defnames[^2].String.Sval : null, create.Defnames[^1].String.Sval)), span);
        Read(statistics, relation.Schemaname.Length == 0 ? new(relation.Relname) : new(relation.Schemaname, relation.Relname), create);
        foreach (var (position, expression) in create.Exprs.Select(node => node.StatsElem.Expr).OfType<Node>().Index())
        {
            ScriptPlaces.Record(statistics, IndexKey.PartOf(position), expression.Unwrap(), statement);
        }

        if (create.StatTypes.Select(node => node.String.Sval).FirstOrDefault(kind => !AllKinds.Contains(kind)) is { } unknown)
        {
            Report(StatisticsMessages.ReasonStatisticsKind(unknown));
        }
        else if (create.Exprs is [{ StatsElem.Expr: not null }] && create.StatTypes.Count > 0)
        {
            Report(StatisticsMessages.ReasonStatisticsAlone());
        }
        else if (create.Exprs is [{ StatsElem.Expr: null }])
        {
            Report(StatisticsMessages.ReasonStatisticsTooFew());
        }
        else if (create.Exprs.Count > MaximumCount)
        {
            Report(StatisticsMessages.ReasonStatisticsTooMany(MaximumCount));
        }

        void Report(Message reason) => context.Diagnostics.Add(new(ObjectDefinition.WrongOption, statistics.Origin, ElementMessages.PGDT1062(statistics.Id, DisplayName, reason)));
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        var places = ScriptPlaces.Take(element);
        if (element.Get(WrittenTable) is not { } written)
        {
            return;
        }

        element.Set(WrittenTable, null);
        var name = QualifiedName.Parse(written);
        if (context.Find(name, TableKind.RelationScope) is not [var table, ..])
        {
            Report(ExpressionResolver.UnknownRelation, ExpressionMessages.PGDT2014(name));
            return;
        }

        if (table.Kind is not (TableKind.KindId or MaterializedViewKind.KindId))
        {
            Refuse(StatisticsMessages.ReasonNotATable(table));
            return;
        }

        element.Set(Table, table);
        context.AddDependency(element.Id, table, location: element.Origin);
        var resolver = new ExpressionResolver(element, table, context);
        var classes = new OperatorClasses(new ProjectCatalog(element, context), context.Options.SearchPath);
        List<ElementId> columns = [.. element.Get(Columns).Select(column => ColumnKind.IdOf(table.Name, column.Name.Name))];
        List<string> expressions = [];
        foreach (var (position, expression) in element.Get(Expressions).Index())
        {
            // (a) is the column a.
            if (resolver.FindBareColumn(expression) is { } bare)
            {
                columns.Add(bare);
            }
            else
            {
                expressions.Add(resolver.Resolve(expression, places.Of(IndexKey.PartOf(position), () => SqlTree.ParseNode(expression))));
            }
        }

        foreach (var id in columns)
        {
            if (context.Symbols.Find(id) is not { } column)
            {
                Report(ExpressionResolver.UnknownColumn, ExpressionMessages.PGDT2012(id.Name.Name, table));
                continue;
            }

            context.AddDependency(element.Id, id, location: element.Origin);
            if (column.Get(ColumnKind.Type) is { } type && classes.FindUsual(IndexMethod.Default, type) is { Class: null, IsCertain: true })
            {
                Report(IndexResolver.NoOperatorClass, IndexMessages.PGDT2028(type, IndexMethod.Default));
            }
        }

        if (columns.GroupBy(column => column).FirstOrDefault(group => group.Count() > 1) is { } repeated)
        {
            Refuse(StatisticsMessages.ReasonStatisticsRepeated(repeated.Key.Name.Name));
        }
        else if (columns.Count == 1 && expressions.Count == 0 && element.Get(Expressions).Length == 1)
        {
            Refuse(StatisticsMessages.ReasonStatisticsTooFew());
        }

        element.Set(Columns, InOrder(columns)).Set(Expressions, [.. expressions]);

        void Report(DiagnosticDescriptor descriptor, Message message) => context.Diagnostics.Add(new(descriptor, element.Origin, message));

        void Refuse(Message reason) => Report(ObjectDefinition.WrongOption, ElementMessages.PGDT1062(element.Id, DisplayName, reason));
    }

    /// <summary>PostgreSQL adds casts to expressions.</summary>
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(context);
        if (!ReferenceEquals(definition, Expressions) || source.Get(Table) is not { } table || !table.Equals(target.Get(Table))
            || source.Get(Expressions) is var wanted && target.Get(Expressions) is var current && wanted.Length != current.Length
            || context.Source.Find(table) is not { } left || context.Target.Find(table) is not { } right)
        {
            return null;
        }

        ComparisonResult[] results = [.. wanted.Zip(current, (first, second) => ColumnKind.CompareExpressions(first, second, left, right, context))];
        return results.Contains(ComparisonResult.Different) ? ComparisonResult.Different
            : results.Contains(ComparisonResult.Unverifiable) ? ComparisonResult.Unverifiable : ComparisonResult.Equal;
    }

    /// <inheritdoc />
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(before);
        if (before.Get(Table) is { } table)
        {
            var sql = new SqlNames(names, table.Name);
            element.Set(Expressions, [.. element.Get(Expressions).Select(expression => sql.InExpression(expression)!)]).Set(Columns, InOrder(element.Get(Columns)));
        }
    }

    /// <inheritdoc />
    protected override bool CanAlter(ElementProperty definition, Difference difference) => ReferenceEquals(definition, Target);

    /// <summary>Statistics stay when the type of a column changes. What changes about them can then wait for it.</summary>
    public override IEnumerable<Operation> Plan(Difference difference, PlanningContext context) =>
        base.Plan(difference, context).Select(operation => operation.Kind == OperationKind.Alter ? operation with { Phase = OperationPhase.Late } : operation);

    /// <inheritdoc />
    protected override IEnumerable<string> GetDefinition(Element element, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        var kinds = element.Get(Kinds);
        var parts = element.Get(Columns).Select(column => SqlIdentifier.Quote(column.Name.Name)).Concat(element.Get(Expressions).Select(expression => $"({expression})"));
        yield return $"CREATE STATISTICS {NameOf(element)}{(kinds.IsEmpty ? "" : $" ({string.Join(", ", kinds)})")} ON {string.Join(", ", parts)} FROM {element.Get(Table)!.Name.ToSql()}";
        if (element.Get(Target) is not null)
        {
            yield return SetTarget(element);
        }
    }

    /// <inheritdoc />
    protected override IEnumerable<string> GetChanges(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        return difference.Find(Target) is null ? [] : [SetTarget(difference.Source!)];
    }

    private string SetTarget(Element element) => $"ALTER STATISTICS {NameOf(element)} SET STATISTICS {element.Get(Target) ?? -1}";
}
