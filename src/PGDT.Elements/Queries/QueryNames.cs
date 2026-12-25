using System.Collections;
using System.Diagnostics.CodeAnalysis;
using Google.Protobuf;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Elements.Expressions;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Queries;

/// <summary>
/// Writes new names in a query. What the query itself calls a table or a column stays: <c>FROM app.t</c> becomes
/// <c>FROM app.u t(a, b)</c>, as PostgreSQL also does when it must.
/// </summary>
internal static class QueryNames
{
    /// <summary>The query once something has another name.</summary>
    /// <param name="sql">A resolved query.</param>
    /// <param name="names">What has another name.</param>
    [return: NotNullIfNotNull(nameof(sql))]
    public static string? Rewrite(string? sql, RenamedNames names)
    {
        if (sql is null || !names.CanBeIn(sql) || SqlTree.ParseNode(sql) is not SelectStmt query)
        {
            return sql;
        }

        var isChanged = false;
        var analysis = QueryAnalysis.Of(query, QuerySources.Of(names.Before));
        foreach (var (node, item) in analysis.Items)
        {
            if (node is not RangeVar table || item.Relation is not { Element: { } id } relation)
            {
                continue;
            }

            var hasNewColumn = item.Output.IsComplete && relation.Output.Columns.Any(column => ColumnKind.IdOf(relation.Name, column.Name) is var old && names.Find(old).Name.Name != column.Name);
            var renamed = names.Find(TableKind.RelationScope, id.Name);
            if (renamed.Equals(id.Name) && !hasNewColumn)
            {
                continue;
            }

            isChanged = true;
            table.Alias ??= new() { Aliasname = table.Relname };
            (table.Schemaname, table.Relname) = (renamed.Qualifier!.Name, renamed.Name);
            if (hasNewColumn)
            {
                table.Alias.Colnames.Clear();
                table.Alias.Colnames.AddRange(item.Output.Columns.Select(column => new Node { String = new() { Sval = column.Name } }));
            }
        }

        if (isChanged)
        {
            WithoutSchemas(query);
        }

        // Types, functions, operators, and the names of sequences.
        var text = isChanged ? PostgresSqlParser.Instance.Deparse(query) : sql;
        return new SqlNames(names).InExpression(text);
    }

    /// <summary>A table with an alias cannot have its schema before a column any more.</summary>
    private static void WithoutSchemas(IMessage root)
    {
        var next = new Stack<IMessage>([root]);
        while (next.TryPop(out var node))
        {
            if (node is ColumnRef { Fields: { Count: 3 } fields })
            {
                fields.RemoveAt(0);
            }

            foreach (var value in node.Descriptor.Fields.InFieldNumberOrder().Select(field => field.Accessor.GetValue(node)))
            {
                foreach (var child in value is IMessage message ? [message] : value is IList list ? list.OfType<IMessage>() : [])
                {
                    next.Push(child);
                }
            }
        }
    }
}
