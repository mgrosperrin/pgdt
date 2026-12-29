using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Queries;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Triggers;

/// <summary>
/// The condition of a trigger. It is read as the one of a query around which <c>OLD</c> and <c>NEW</c> are two rows of the
/// table.
/// </summary>
internal static class TriggerCondition
{
    /// <summary>What the condition can use.</summary>
    public static QueryParameters RowsOf(ElementId trigger) => new("", []) { RowsOf = trigger.Name.Qualifier };

    /// <summary>The query with the condition, or <see langword="null"/>.</summary>
    public static SelectStmt? Parse(string? sql) => sql is null ? null : SqlTree.ParseNode($"(SELECT WHERE {sql})") as SelectStmt;

    /// <summary>The condition of a query.</summary>
    public static string ToSql(SelectStmt query) => PostgresSqlParser.Instance.Deparse(query.WhereClause.Unwrap()!);

    /// <summary>Whether two conditions are the same.</summary>
    public static ComparisonResult Compare(string wanted, Element source, Model sourceModel, string current, Element target, Model targetModel) =>
        Parse(wanted) is { } left && Parse(current) is { } right
            ? QueryComparison.Compare(left, sourceModel, right, targetModel, (RowsOf(source.Id), RowsOf(target.Id))) : ComparisonResult.Unverifiable;

    /// <summary>The condition once something has another name.</summary>
    /// <param name="sql">The condition.</param>
    /// <param name="before">The trigger with the old names.</param>
    /// <param name="names">What has another name.</param>
    public static string? Rewrite(string? sql, Element before, RenamedNames names) =>
        sql is null || !names.CanBeIn(sql) || Parse(sql) is not { } query ? sql : ToSql((SelectStmt)QueryNames.Rewrite(query, names, RowsOf(before.Id)));
}
