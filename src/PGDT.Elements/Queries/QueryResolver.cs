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
    /// <param name="query">The query.</param>
    /// <param name="element">The element.</param>
    /// <param name="context">What the project has.</param>
    /// <param name="locate">The place of a node in the script, when it is known. Without it, a problem is at the name of the element.</param>
    /// <returns>What the query means.</returns>
    public static QueryAnalysis Resolve(SelectStmt query, ElementBuilder element, ResolutionContext context, Func<int, SourceLocation?>? locate = null)
    {
        var analysis = QueryAnalysis.Of(query, QuerySources.Of(context));
        foreach (var (descriptor, message, location) in analysis.Problems.DistinctBy(problem => (problem.Descriptor, problem.Message)))
        {
            context.Diagnostics.Add(new(descriptor, locate?.Invoke(location) ?? element.Origin, message));
        }

        AddDependencies(analysis, element.Id, element.Origin, context);
        foreach (var select in analysis.Outputs.Keys.Cast<SelectStmt>())
        {
            ExpandStars(select, analysis);
        }

        new ExpressionResolver(element, table: null, context, query: analysis, body: locate is null ? null : new(context.Options.SearchPath, locate)).Resolve(query);
        return analysis;
    }

    /// <summary>Records the tables, the views and the columns that a statement uses.</summary>
    public static void AddDependencies(QueryAnalysis analysis, ElementId element, SourceLocation? origin, ResolutionContext context, DependencyKind kind = DependencyKind.Normal)
    {
        var used = analysis.Items.Values.Select(item => item.Relation?.Element).OfType<ElementId>()
            .Concat(analysis.Uses.Values.Concat(analysis.Stars.Values.SelectMany(star => star).Select(item => item.Column.Use))
                .Concat(analysis.Merged.Values.SelectMany(pairs => pairs).SelectMany(pair => new[] { pair.Left, pair.Right }).OfType<ColumnUse>())
                .Where(use => use.Index >= 0 && use.Item.Relation?.Element is not null)
                .Select(use => ColumnKind.IdOf(use.Item.Relation!.Name, use.Item.NameOf(use.Index))).Where(id => context.Symbols.Find(id) is not null));
        foreach (var id in used.Distinct().Order())
        {
            context.AddDependency(element, id, kind, location: origin);
        }
    }

    /// <summary>
    /// The server does the same when it creates the view: a column that comes later is not in it. The columns of a table
    /// can also have another order there.
    /// </summary>
    public static void ExpandStars(SelectStmt select, QueryAnalysis analysis)
    {
        if (!select.TargetList.Any(target => target.ResTarget.Val.ColumnRef is { } column && analysis.Stars.ContainsKey(column)))
        {
            return;
        }

        var visible = analysis.Visible[select];
        ImmutableArray<Node> targets = [.. select.TargetList.SelectMany(target => target.ResTarget.Val.ColumnRef is { } column && analysis.Stars.TryGetValue(column, out var star)
            ? Expand(star, visible)?.Select(value => new Node { ResTarget = new() { Val = new() { ColumnRef = value } } }) ?? [target] : [target])];
        select.TargetList.Clear();
        select.TargetList.AddRange(targets);
    }

    /// <summary>The columns of a star, or <see langword="null"/> when some have no name of their own in the query.</summary>
    private static List<ColumnRef>? Expand(ImmutableArray<(VisibleItem Item, VisibleColumn Column)> star, ImmutableArray<VisibleItem> visible)
    {
        var result = new List<ColumnRef>();
        foreach (var columns in star.GroupBy(entry => entry.Item, entry => entry.Column, ReferenceEqualityComparer.Instance))
        {
            var item = (VisibleItem)columns.Key!;
            ImmutableArray<ColumnRef?> names = [.. columns.Select(column => Write(item, column, visible))];
            if (!names.Contains(null))
            {
                result.AddRange(names!);
            }

            // SELECT * FROM (SELECT * FROM t x, t y) s: two columns have the same name, and only s.* means both. Nothing
            // changes their order there, unlike the one of a table.
            else if (item.Name is { } name && item.Item.Relation is null && visible.Count(other => other.Name == name) == 1)
            {
                result.Add(new() { Fields = { ToNode(name), new Node { AStar = new() } } });
            }
            else
            {
                return null;
            }
        }

        return result;
    }

    /// <summary>The name that means a column, and nothing else.</summary>
    private static ColumnRef? Write(VisibleItem item, VisibleColumn column, ImmutableArray<VisibleItem> visible)
    {
        // What a join merges has no table.
        var table = item.Item.Node is JoinExpr && item.Name is null ? column.Use.Item != item.Item && column.Use.ConvertedTo is null ? NameOf(column) : null : item.Name;
        ImmutableArray<VisibleItem> named = [.. visible.Where(other => other.Name is not null && other.Name == table)];

        // FROM a.t, b.t: only the schema tells them apart.
        var owner = named is [var only] ? only : named.FirstOrDefault(other => other.Item == (item.Name is null ? column.Use.Item : item.Item));
        if (table is not null && owner is not null && owner.Columns.Count(other => other.Name == column.Name) == 1 && (named.Length == 1 || owner.FullName is not null))
        {
            var reference = new ColumnRef();
            reference.Fields.AddRange((named.Length == 1 ? [table] : owner.FullName!.Parts.AsEnumerable()).Append(column.Name).Select(ToNode));
            return reference;
        }

        return visible.Where(other => other.AreColumnsVisible).SelectMany(other => other.Columns).Count(other => other.Name == column.Name) == 1
            ? new() { Fields = { ToNode(column.Name) } } : null;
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
