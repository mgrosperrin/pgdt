using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Tables;
using PgSqlParser;

namespace PGDT.Elements.Queries;

/// <summary>
/// Gives complete names to what a query uses, writes the columns of each star, and records the dependencies. The names of
/// the columns stay as they are written.
/// </summary>
internal static class QueryResolver
{
    /// <summary>Resolves the query of an element, which it changes.</summary>
    /// <returns>What the query means.</returns>
    public static QueryAnalysis Resolve(SelectStmt query, ElementBuilder element, ResolutionContext context)
    {
        var analysis = QueryAnalysis.Of(query, QuerySources.Of(context));
        foreach (var (descriptor, message) in analysis.Problems.Distinct())
        {
            context.Diagnostics.Add(new(descriptor, element.Origin, message));
        }

        AddDependencies(analysis, element, context);
        foreach (var select in analysis.Outputs.Keys.Cast<SelectStmt>())
        {
            ExpandStars(select, analysis);
        }

        new ExpressionResolver(element, table: null, context, query: analysis).Resolve(query);
        return analysis;
    }

    private static void AddDependencies(QueryAnalysis analysis, ElementBuilder element, ResolutionContext context)
    {
        var used = analysis.Items.Values.Select(item => item.Relation?.Element).OfType<ElementId>()
            .Concat(analysis.Uses.Values.Concat(analysis.Stars.Values.SelectMany(star => star).Select(item => item.Column.Use))
                .Concat(analysis.Merged.Values.SelectMany(pairs => pairs).SelectMany(pair => new[] { pair.Left, pair.Right }).OfType<ColumnUse>())
                .Where(use => use.Index >= 0 && use.Item.Relation?.Element is not null)
                .Select(use => ColumnKind.IdOf(use.Item.Relation!.Name, use.Item.NameOf(use.Index))).Where(id => context.Symbols.Find(id) is not null));
        foreach (var id in used.Distinct().Order())
        {
            context.AddDependency(element.Id, id, location: element.Origin);
        }
    }

    /// <summary>The server does the same when it creates the view: a column that comes later is not in it.</summary>
    private static void ExpandStars(SelectStmt select, QueryAnalysis analysis)
    {
        if (!select.TargetList.Any(target => target.ResTarget.Val.ColumnRef is { } column && analysis.Stars.ContainsKey(column)))
        {
            return;
        }

        ImmutableArray<Node> targets = [.. select.TargetList.SelectMany(target => target.ResTarget.Val.ColumnRef is { } column && analysis.Stars.TryGetValue(column, out var star)
            ? star.Select(item => new Node { ResTarget = new() { Val = new() { ColumnRef = Write(item.Item, item.Column) } } }) : [target])];
        select.TargetList.Clear();
        select.TargetList.AddRange(targets);
    }

    private static ColumnRef Write(VisibleItem item, VisibleColumn column)
    {
        // What a join merges has no table.
        var table = item.Item.Node is JoinExpr && item.Name is null && column.Use.Item != item.Item && column.Use.ConvertedTo is null ? NameOf(column) : item.Name;
        var reference = new ColumnRef();
        if (table is not null)
        {
            reference.Fields.Add(ToNode(table));
        }

        reference.Fields.Add(ToNode(column.Name));
        return reference;
    }

    private static string? NameOf(VisibleColumn column) => column.Use.Item.Node switch
    {
        RangeVar table => column.Use.Item.Output.Columns[column.Use.Index].Name == column.Name ? table.Alias?.Aliasname ?? table.Relname : null,
        RangeSubselect query => query.Alias?.Aliasname,
        RangeFunction function => function.Alias?.Aliasname,
        _ => null,
    };

    private static Node ToNode(string text) => new() { String = new() { Sval = text } };
}
