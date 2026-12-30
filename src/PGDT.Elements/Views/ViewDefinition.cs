using System.Collections.Immutable;
using PGDT.Comparison.Normalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Queries;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Views;

/// <summary>What views and materialized views have in common: a query, and columns that come from it.</summary>
internal static class ViewDefinition
{
    /// <summary>The query, with complete names and without any star.</summary>
    public static readonly ElementProperty<string?> Query = ElementProperty.Sql("query", ViewMessages.ViewPropertyQuery());

    /// <summary>The names after the one of the view, which the columns get. Only kept when the columns are not known.</summary>
    public static readonly ElementProperty<ImmutableArray<string>> ColumnNames =
        ElementProperty.TextList("columnNames", ViewMessages.ViewPropertyColumnNames(), PropertyComparison.NotCompared);

    /// <summary>Whether PGDT does not know the columns, because the query uses something that nobody described.</summary>
    public static readonly ElementProperty<bool> HasUnknownColumns =
        ElementProperty.Flag("hasUnknownColumns", ViewMessages.ViewPropertyUnknownColumns(), PropertyComparison.NotCompared);

    /// <summary>The kinds that have rows, and so a type of their own.</summary>
    public static ImmutableArray<string> RowKinds { get; } = [TableKind.KindId, ViewKind.KindId, MaterializedViewKind.KindId];

    /// <summary>Whether a kind is a view, materialized or not.</summary>
    public static bool IsView(string? kind) => kind is ViewKind.KindId or MaterializedViewKind.KindId;

    /// <summary>Reads the query and the names of the columns.</summary>
    public static void Bind(ElementBuilder view, SelectStmt query, IEnumerable<Node> names, ParsedStatement statement, BindingContext context)
    {
        if (query.IntoClause is not null)
        {
            UnsupportedClause.Report("INTO", -1, statement, context);
        }

        view.Set(Query, PostgresSqlParser.Instance.Deparse(query)).Set(ColumnNames, [.. names.Select(name => name.String.Sval)]);
        ScriptPlaces.Record(view, Query.Name, query, statement);
    }

    /// <summary>The query as a tree, which the caller can change.</summary>
    public static SelectStmt? QueryOf(Element view) => view.Get(Query) is { } sql ? SqlTree.ParseNode(sql) as SelectStmt : null;

    /// <summary>What the query reads: its columns must be known before those of the view.</summary>
    public static ImmutableArray<ElementTarget> GetTemplates(Element view) =>
        QueryOf(view) is { } query ? [.. QuerySources.FindRelations(query).Concat(QuerySources.FindTypes(query).Where(type => type.Name != view.Id.Name.Name)).Select(name => new ElementTarget(TableKind.RelationScope, name))] : [];

    /// <summary>Gives the view its columns.</summary>
    public static void Expand(ElementBuilder view, ExpansionContext context)
    {
        if (QueryOf(view.Build()) is not { } query)
        {
            return;
        }

        var names = view.Get(ColumnNames);
        var output = QueryAnalysis.Of(query, QuerySources.Of(context)).Output;
        view.Set(HasUnknownColumns, !output.IsComplete);
        if (!output.IsComplete)
        {
            return;
        }

        if (names.Length > output.Columns.Length)
        {
            Report(QueryProblems.TooManyAliases, QueryMessages.PGDT2039(view.Id.Name.ToString(), output.Columns.Length, names.Length));
        }

        view.Set(ColumnNames, []);
        foreach (var (index, column) in output.Columns.Index())
        {
            var id = ColumnKind.IdOf(view.Id.Name, index < names.Length ? names[index] : column.Name);
            if (view.HasChild(id))
            {
                Report(QueryProblems.RepeatedColumn, QueryMessages.PGDT2040(view.Id.Name.ToString(), id.Name.Name));
                continue;
            }

            if (column.Type is "record" or "record[]")
            {
                Report(QueryProblems.RecordColumn, QueryMessages.PGDT2047(view.Id.Name.ToString(), id.Name.Name));
            }

            view.AddChild(new ElementBuilder(id) { Origin = view.Origin }.Set(ColumnKind.Position, index + 1).Set(ColumnKind.Type, column.Type));
        }

        void Report(DiagnosticDescriptor descriptor, Core.Messages.Message message) => context.Diagnostics.Add(new(descriptor, view.Origin, message));
    }

    /// <summary>Gives complete names to the query, and records what it uses.</summary>
    public static void Resolve(ElementBuilder view, ResolutionContext context)
    {
        if (QueryOf(view.Build()) is { } query)
        {
            var sql = view.Get(Query)!;
            QueryResolver.Resolve(query, view, context, ScriptPlaces.Take(view).Of(Query.Name, () => SqlTree.ParseNode(sql)));
            view.Set(Query, PostgresSqlParser.Instance.Deparse(query));
        }
    }

    /// <summary>The columns, in order.</summary>
    public static IEnumerable<Element> ColumnsOf(Element view) => view.Children.Where(child => child.Id.Kind == ColumnKind.KindId).OrderBy(child => child.Get(ColumnKind.Position));

    /// <summary>What <c>CREATE</c> says before the query.</summary>
    public static string NameToSql(Element view)
    {
        ImmutableArray<string> names = view.Get(HasUnknownColumns) ? view.Get(ColumnNames) : [.. ColumnsOf(view).Select(column => column.Id.Name.Name)];
        return view.Id.Name.ToSql() + (names.IsEmpty ? "" : $" ({string.Join(", ", names.Select(SqlIdentifier.Quote))})");
    }

    /// <summary>
    /// Whether <c>CREATE OR REPLACE VIEW</c> refuses the new columns: it only adds some at the end. When nobody knows the
    /// columns, it is worth a try, since nothing is lost.
    /// </summary>
    /// <param name="source">The view of the Source.</param>
    /// <param name="target">The one of the Target.</param>
    /// <param name="hasOtherQuery">Whether the queries are, or can be, different. When they are the same, only a table changed, and its change creates the view again.</param>
    public static bool HasOtherColumns(Element source, Element target, bool hasOtherQuery)
    {
        if (source.Get(HasUnknownColumns) || target.Get(HasUnknownColumns))
        {
            return false;
        }

        ImmutableArray<Element> wanted = [.. ColumnsOf(source)], current = [.. ColumnsOf(target)];
        return wanted.Length < current.Length || current.Zip(wanted).Any(pair => pair.First.Id.Name.Name != pair.Second.Id.Name.Name
            || (hasOtherQuery && HasOtherType((pair.Second, pair.First))));
    }

    /// <summary>Compares two queries, whatever the names of the columns are.</summary>
    public static ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!ReferenceEquals(definition, Query) || QueryOf(source) is not { } wanted || QueryOf(target) is not { } current)
        {
            return null;
        }

        // Two queries whose columns have other types are not the same, even when PGDT does not understand all of them. The
        // comparison reads a column of a domain as a value of the type under it.
        return ColumnsOf(source).Zip(ColumnsOf(target)).Any(HasOtherType) ? ComparisonResult.Different
            : QueryComparison.Compare(wanted, context.Source, current, context.Target);
    }

    private static bool HasOtherType((Element Source, Element Target) column) => column.Source.Get(ColumnKind.Type) is { } wanted && column.Target.Get(ColumnKind.Type) is { } current
        && TypeNameNormalizer.Normalize(wanted) != TypeNameNormalizer.Normalize(current);
}
