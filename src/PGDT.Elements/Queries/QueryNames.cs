using System.Collections;
using System.Diagnostics.CodeAnalysis;
using Google.Protobuf;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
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

        // Types, functions, operators, and the names of sequences.
        return new SqlNames(names, areCallsDone: true).InExpression(RewriteTables(query, names, parameters: null) ? PostgresSqlParser.Instance.Deparse(query) : sql);
    }

    /// <summary>A statement in a function once something has another name. It changes the statement.</summary>
    /// <param name="statement">A resolved statement.</param>
    /// <param name="names">What has another name.</param>
    /// <param name="parameters">What the function gives to it.</param>
    public static IMessage Rewrite(IMessage statement, RenamedNames names, QueryParameters parameters)
    {
        var canRead = QueryAnalysis.CanRead(statement);
        if (canRead)
        {
            RewriteTables(statement, names, parameters);
        }

        new SqlNames(names, areCallsDone: canRead).InStatement(statement);
        return statement;
    }

    /// <summary>A query whose condition is all that counts. It changes the query.</summary>
    /// <param name="query">A resolved query.</param>
    /// <param name="table">What it reads. The condition cannot keep an old name of the table, nor of its columns.</param>
    /// <param name="names">What has another name.</param>
    public static SelectStmt RewriteCondition(SelectStmt query, RangeVar table, RenamedNames names)
    {
        var analysis = QueryAnalysis.Of(query, QuerySources.Of(names.Before));
        List<ColumnRef> own = [.. analysis.Uses.Where(item => ReferenceEquals(item.Value.Item.Node, table)).Select(item => item.Key).OfType<ColumnRef>()];
        List<bool> isRow = [.. own.Select(column => column.Fields[^1].AStar is not null || analysis.Uses[column].Index == ColumnUse.WholeRow)];
        var name = new QualifiedName(table.Schemaname, table.Relname);
        RewriteTables(query, names, parameters: null, table);
        new SqlNames(names, areCallsDone: true).InStatement(query);

        // With the schema, a name cannot mean the alias of a query inside.
        var renamed = names.Find(TableKind.RelationScope, name);
        foreach (var (column, isWhole) in own.Zip(isRow))
        {
            if (!renamed.Equals(name) && (isWhole || column.Fields.Count > 1))
            {
                var last = isWhole ? new Node { AStar = new() } : column.Fields[^1];
                column.Fields.Clear();
                column.Fields.AddRange(renamed.Parts.Select(part => new Node { String = new() { Sval = part } }).Append(last));
            }
        }

        return query;
    }

    private static bool RewriteTables(IMessage query, RenamedNames names, QueryParameters? parameters, RangeVar? own = null)
    {
        var analysis = QueryAnalysis.Of(query, QuerySources.Of(names.Before), parameters);
        var isChanged = Overloads.Rename(query, names, analysis.Calls);
        var changed = ChangedTables(query).Append(own).OfType<object>().ToHashSet(ReferenceEqualityComparer.Instance);
        var renamedTables = new HashSet<object>(ReferenceEqualityComparer.Instance);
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
            if (!ReferenceEquals(table, own))
            {
                renamedTables.Add(table);
            }

            table.Alias ??= new() { Aliasname = table.Relname };
            (table.Schemaname, table.Relname) = (renamed.Qualifier!.Name, renamed.Name);
            if (hasNewColumn && !changed.Contains(table))
            {
                table.Alias.Colnames.Clear();
                table.Alias.Colnames.AddRange(item.Output.Columns.Select(column => new Node { String = new() { Sval = column.Name } }));
            }
        }

        // A table with an alias cannot have its schema before a column any more.
        foreach (var column in analysis.Uses.Where(use => renamedTables.Contains(use.Value.Item.Node)).Select(use => use.Key).OfType<ColumnRef>().Where(column => column.Fields.Count == 3))
        {
            column.Fields.RemoveAt(0);
        }

        // The table that a statement changes cannot have other names for its columns, and an argument has none.
        foreach (var (node, use) in analysis.Uses)
        {
            if (use.Index < 0 || (use.Item.Parameter == 0 && use.Item.Node is not (OnConflictClause or string) && !changed.Contains(use.Item.Node)))
            {
                continue;
            }

            var old = use.Item.Output.Columns[use.Index].Name;
            var owner = use.Item.Parameter == 0 ? use.Item.Relation?.Name : TypeNames.NameOf(parameters!.Columns[use.Item.Parameter - 1].Type ?? "").Name;
            if (owner is null || (NewNameOf(ColumnKind.IdOf(owner, old)) ?? NewNameOf(new(AttributeKind.KindId, owner.Append(old)))) is not { } name)
            {
                continue;
            }

            isChanged = true;
            if (node is ResTarget target)
            {
                target.Name = name;
            }
            else if (node is ColumnRef { Fields: [.., { String: { } field }] })
            {
                field.Sval = name;
            }
        }

        foreach (var key in ConflictsOf(query).SelectMany(insert => insert.OnConflictClause.Infer?.IndexElems.Select(node => (insert.Relation, node.IndexElem)) ?? []))
        {
            if (key.IndexElem.Name.Length > 0 && analysis.Items.GetValueOrDefault(key.Relation)?.Relation is { } relation && NewNameOf(ColumnKind.IdOf(relation.Name, key.IndexElem.Name)) is { } name)
            {
                isChanged = true;
                key.IndexElem.Name = name;
            }
        }

        string? NewNameOf(ElementId id) => names.Find(id).Name.Name is var name && name != id.Name.Name ? name : null;

        return isChanged;
    }

    private static IEnumerable<RangeVar> ChangedTables(IMessage query) => All(query).Select(node => node switch
    {
        InsertStmt insert => insert.Relation,
        UpdateStmt update => update.Relation,
        DeleteStmt delete => delete.Relation,
        MergeStmt merge => merge.Relation,
        _ => null,
    }).OfType<RangeVar>();

    private static IEnumerable<InsertStmt> ConflictsOf(IMessage query) => All(query).OfType<InsertStmt>().Where(insert => insert.OnConflictClause is not null);

    private static IEnumerable<IMessage> All(IMessage root)
    {
        var next = new Stack<IMessage>([root]);
        while (next.TryPop(out var node))
        {
            yield return node;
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
