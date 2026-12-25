using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Queries;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Security;

/// <summary>A condition of a policy. It is read as the one of a query on the table.</summary>
internal static class PolicyCondition
{
    /// <summary>The query with the condition, or <see langword="null"/>.</summary>
    /// <param name="sql">The condition.</param>
    /// <param name="table">The name of the table.</param>
    public static SelectStmt? Parse(string? sql, QualifiedName table) => sql is null ? null : SqlTree.ParseNode($"(SELECT FROM {table.ToSql()} WHERE {sql})") as SelectStmt;

    /// <summary>The condition of a query.</summary>
    public static string ToSql(SelectStmt query) => PostgresSqlParser.Instance.Deparse(query.WhereClause.Unwrap()!);

    /// <summary>The table of the policy in the query, and not what a query inside the condition reads.</summary>
    public static RangeVar TableOf(SelectStmt query) => query.FromClause[0].RangeVar;

    /// <summary>Whether two conditions are the same.</summary>
    public static ComparisonResult Compare(string wanted, Element source, Model sourceModel, string current, Element target, Model targetModel) =>
        Parse(wanted, source.Id.Name.Qualifier!) is { } left && Parse(current, target.Id.Name.Qualifier!) is { } right
            ? QueryComparison.Compare(left, sourceModel, right, targetModel) : ComparisonResult.Unverifiable;

    /// <summary>The condition once something has another name.</summary>
    /// <param name="sql">The condition.</param>
    /// <param name="before">The policy with the old names.</param>
    /// <param name="names">What has another name.</param>
    public static string? Rewrite(string? sql, Element before, RenamedNames names) =>
        sql is null || !names.CanBeIn(sql) || Parse(sql, before.Id.Name.Qualifier!) is not { } query ? sql : ToSql(QueryNames.RewriteCondition(query, TableOf(query), names));
}
