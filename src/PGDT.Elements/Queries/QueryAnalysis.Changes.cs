using System.Collections.Immutable;
using Google.Protobuf;
using Google.Protobuf.Collections;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PgSqlParser;

namespace PGDT.Elements.Queries;

/// <summary>The statements that change data. Only the body of a function has them.</summary>
internal sealed partial class QueryAnalysis
{
    private QueryOutput ReadStatement(IMessage statement, QueryScope? outer, ImmutableDictionary<string, CommonTable> tables)
    {
        if (statement is SelectStmt query)
        {
            return Read(query, outer, tables);
        }

        var scope = new QueryScope(outer, tables);
        var output = statement switch
        {
            InsertStmt insert => ReadInsert(insert, scope),
            UpdateStmt update => ReadUpdate(update, scope),
            DeleteStmt delete => ReadDelete(delete, scope),
            MergeStmt merge => ReadMerge(merge, scope),
            CallStmt call => ReadCall(call, scope),
            _ => throw new ArgumentException($"{statement.Descriptor.Name} is not a query.", nameof(statement)),
        };
        _outputs[statement] = output;
        _visible[statement] = scope.Items;
        return output;
    }

    private QueryOutput ReadCall(CallStmt call, QueryScope scope)
    {
        foreach (var argument in call.Funccall.Args)
        {
            Visit(argument, scope);
        }

        return new([], IsComplete: true);
    }

    private QueryOutput ReadInsert(InsertStmt insert, QueryScope scope)
    {
        Read(insert.WithClause, scope);
        var target = ReadTarget(insert.Relation, scope);
        CheckColumns(insert.Cols, target);
        if (insert.SelectStmt?.SelectStmt is { } source)
        {
            // It does not see the table.
            var given = Read(source, scope.Outer, scope.Tables);
            var count = insert.Cols.Count > 0 ? insert.Cols.Count : target.Item.Output.IsComplete ? target.Columns.Length : int.MaxValue;

            // Without a list of columns, the last ones can be missing.
            if (given.IsComplete && (given.Columns.Length > count || (insert.Cols.Count > 0 && given.Columns.Length < count)))
            {
                Report(QueryProblems.WrongValueCount, QueryMessages.PGDT2061(given.Columns.Length, count, target.Item.Relation?.Name.ToString() ?? insert.Relation.Relname), insert.Relation.Location);
            }

            foreach (var row in ValuesOf(source))
            {
                Assign(insert.Cols, row, target);
            }
        }

        scope.Items = [target];
        if (insert.OnConflictClause is { } conflict)
        {
            Visit(conflict.Infer, scope);
            var excluded = new VisibleItem(new(++_count, conflict) { Relation = target.Item.Relation, Output = target.Item.Output }, "excluded", []);
            var both = new QueryScope(scope.Outer, scope.Tables) { Items = [target, excluded with { Columns = ColumnsOf(excluded.Item) }] };
            CheckColumns(conflict.TargetList, target);
            VisitValues(conflict.TargetList, both);
            VisitBeforeGroups(conflict.WhereClause, both);
        }

        return ReadReturning(insert.ReturningClause, target, scope);
    }

    private QueryOutput ReadUpdate(UpdateStmt update, QueryScope scope)
    {
        Read(update.WithClause, scope);
        var target = ReadTarget(update.Relation, scope);
        AddItems(scope, [target]);
        ReadFrom(update.FromClause, scope);
        CheckColumns(update.TargetList, target);
        VisitValues(update.TargetList, scope);
        VisitBeforeGroups(update.WhereClause, scope);
        return ReadReturning(update.ReturningClause, target, scope);
    }

    private QueryOutput ReadDelete(DeleteStmt delete, QueryScope scope)
    {
        Read(delete.WithClause, scope);
        var target = ReadTarget(delete.Relation, scope);
        AddItems(scope, [target]);
        ReadFrom(delete.UsingClause, scope);
        VisitBeforeGroups(delete.WhereClause, scope);
        return ReadReturning(delete.ReturningClause, target, scope);
    }

    private QueryOutput ReadMerge(MergeStmt merge, QueryScope scope)
    {
        Read(merge.WithClause, scope);
        var target = ReadTarget(merge.Relation, scope);
        var source = ReadItem(merge.SourceRelation, scope, []);
        AddItems(scope, [target]);
        AddItems(scope, source);
        VisitBeforeGroups(merge.JoinCondition, scope);
        foreach (var when in merge.MergeWhenClauses.Select(node => node.MergeWhenClause))
        {
            var seen = new QueryScope(scope.Outer, scope.Tables)
            {
                Items = when.MatchKind switch
                {
                    MergeMatchKind.MergeWhenNotMatchedByTarget => source,
                    MergeMatchKind.MergeWhenNotMatchedBySource => [target],
                    _ => scope.Items,
                },
            };
            VisitBeforeGroups(when.Condition, seen);
            CheckColumns(when.TargetList, target);
            VisitValues(when.TargetList, seen);
            foreach (var value in when.Values)
            {
                Visit(value, seen);
            }

            Assign(when.TargetList, when.Values, target);
            var count = when.TargetList.Count > 0 ? when.TargetList.Count : target.Item.Output.IsComplete ? target.Columns.Length : int.MaxValue;
            if (when.CommandType == CmdType.CmdInsert && when.Values.Count > 0 && (when.Values.Count > count || (when.TargetList.Count > 0 && when.Values.Count < count)))
            {
                Report(QueryProblems.WrongValueCount, QueryMessages.PGDT2061(when.Values.Count, count, target.Item.Relation?.Name.ToString() ?? merge.Relation.Relname), merge.Relation.Location);
            }
        }

        return ReadReturning(merge.ReturningClause, target, scope);
    }

    private void Read(WithClause? with, QueryScope scope)
    {
        if (with is not null)
        {
            ReadTables(with, scope);
        }
    }

    /// <summary>The table that a statement changes: a query of <c>WITH</c> with its name does not count.</summary>
    private VisibleItem ReadTarget(RangeVar table, QueryScope scope) => ReadTable(table, new QueryScope(scope.Outer, ImmutableDictionary<string, CommonTable>.Empty));

    private void ReadFrom(IEnumerable<Node> from, QueryScope scope)
    {
        var target = scope.Items;
        foreach (var node in from)
        {
            // What says LATERAL sees what is before it, but not the table that changes.
            AddItems(scope, ReadItem(node, scope, scope.Items.RemoveRange(target)));
        }
    }

    /// <summary>The columns that get values must be in the table.</summary>
    private void CheckColumns(IEnumerable<Node> columns, VisibleItem target)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var column in columns.Select(node => node.ResTarget).Where(column => column.Name.Length > 0))
        {
            if (target.Item.Output.IsComplete && target.Item.Relation is { } relation && !target.Columns.Any(known => known.Name == column.Name))
            {
                Report(ExpressionResolver.UnknownColumn, ExpressionMessages.PGDT2012(new QualifiedName(column.Name), relation.Name), column.Location);
            }
            else if (!seen.Add(column.Name) && column.Indirection.Count == 0)
            {
                Report(QueryProblems.RepeatedValue, QueryMessages.PGDT2063(column.Name), column.Location);
            }
            else if (target.Columns.FirstOrDefault(known => known.Name == column.Name) is { } found)
            {
                _uses.TryAdd(column, found.Use);
            }
        }
    }

    /// <summary>The rows that a query says itself, value by value.</summary>
    private static IEnumerable<IReadOnlyList<Node>> ValuesOf(SelectStmt query) => query.ValuesLists.Count > 0 ? query.ValuesLists.Select(row => row.List.Items)
        : query.Op == SetOperation.SetopNone ? [[.. query.TargetList.Select(target => target.ResTarget.Val)]] : [];

    private void Assign(RepeatedField<Node> columns, IReadOnlyList<Node> values, VisibleItem target)
    {
        for (var index = 0; index < values.Count; index++)
        {
            var type = columns.Count == 0 ? target.Columns.ElementAtOrDefault(index)?.Use.Type
                : columns.ElementAtOrDefault(index)?.ResTarget is { Indirection.Count: 0 } column ? target.Columns.FirstOrDefault(known => known.Name == column.Name)?.Use.Type : null;
            if (type is not null)
            {
                _assigned.Add((values[index], type));
            }
        }
    }

    private void VisitValues(IEnumerable<Node> targets, QueryScope scope)
    {
        MultiAssignRef? first = null;
        foreach (var target in targets.Select(node => node.ResTarget))
        {
            // The parser gives a copy of (1, 2) to each column. With only one, all of them say the same thing after a change.
            if (target.Val?.MultiAssignRef is { } part)
            {
                first = part.Colno == 1 ? part : first;
                part.Source = first!.Source;
            }

            foreach (var index in target.Indirection)
            {
                Visit(index, scope);
            }

            if (target.Indirection.Count == 0 && _uses.GetValueOrDefault(target)?.Type is { } type)
            {
                _assigned.Add((target.Val is { MultiAssignRef: { Source.RowExpr: { } row, Colno: var place } } && place <= row.Args.Count ? row.Args[place - 1] : target.Val!, type));
            }

            // (a, b) = (SELECT ...): each column has the same query.
            if (target.Val?.MultiAssignRef is not { } several)
            {
                Visit(target.Val, scope);
            }
            else if (several.Colno == 1)
            {
                Visit(several.Source, scope);
            }
        }
    }

    private QueryOutput ReadReturning(ReturningClause? returning, VisibleItem target, QueryScope scope)
    {
        if (returning is null)
        {
            return new([], IsComplete: true);
        }

        // PostgreSQL 18 has names for the row before and for the row after, which the clause can change.
        var names = returning.Options.Select(node => node.ReturningOption).ToDictionary(option => option.Option, option => option.Value);
        var rows = new[] { (ReturningOptionKind.ReturningOptionOld, "old"), (ReturningOptionKind.ReturningOptionNew, "new") }
            .Select(row => names.GetValueOrDefault(row.Item1, row.Item2)).Where(name => scope.Items.All(item => item.Name != name))
            .Select(name => (Name: name, Item: new RangeItem(++_count, name) { Relation = target.Item.Relation, Output = target.Item.Output, HasNamedType = target.Item.HasNamedType }))
            .Select(row => new VisibleItem(row.Item, row.Name, ColumnsOf(row.Item), AreColumnsVisible: false)).ToList();
        return ReadTargets(returning.Exprs, new(scope.Outer, scope.Tables) { Items = [.. scope.Items, .. rows] });
    }
}
