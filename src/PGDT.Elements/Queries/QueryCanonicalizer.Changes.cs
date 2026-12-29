using System.Collections.Immutable;
using Google.Protobuf.Collections;
using PgSqlParser;

namespace PGDT.Elements.Queries;

/// <summary>The statements that change data: PostgreSQL writes the columns that they give values to, and the types of texts.</summary>
internal sealed partial class QueryCanonicalizer
{
    private void WriteInsert(InsertStmt insert)
    {
        var target = _analysis.Items[insert.Relation];
        if (insert.SelectStmt?.SelectStmt is { } source && _analysis.Outputs.TryGetValue(source, out var given))
        {
            AddColumns(insert.Cols, target, given.Columns.Length);
            Write(source, TypesOf(insert.Cols, target));
        }

        if (insert.OnConflictClause is { } conflict)
        {
            WriteAssignments(conflict.TargetList, target);
        }

        WriteReturning(insert.ReturningClause);
    }

    private void WriteMerge(MergeStmt merge)
    {
        var target = _analysis.Items[merge.Relation];
        foreach (var when in merge.MergeWhenClauses.Select(node => node.MergeWhenClause))
        {
            if (when.CommandType != CmdType.CmdInsert)
            {
                WriteAssignments(when.TargetList, target);
                continue;
            }

            AddColumns(when.TargetList, target, when.Values.Count);
            var types = TypesOf(when.TargetList, target);
            Set(when.Values, when.Values.Select((value, index) => Convert(value, types.ElementAtOrDefault(index), isValue: false)));
        }

        WriteReturning(merge.ReturningClause);
    }

    /// <summary><c>(a, b) = (1, 2)</c> is <c>a = 1, b = 2</c>.</summary>
    private void WriteAssignments(IReadOnlyCollection<Node> targets, RangeItem item)
    {
        var types = TypesOf(targets, item);
        foreach (var (index, target) in targets.Select(node => node.ResTarget).Index())
        {
            if (target.Val?.MultiAssignRef is { } several)
            {
                // The first one has the query for all of them.
                if (several.Source?.RowExpr is { } row && several.Colno <= row.Args.Count)
                {
                    target.Val = row.Args[several.Colno - 1];
                }
                else if (several.Colno > 1)
                {
                    several.Source = null;
                }
            }

            if (target.Val is { MultiAssignRef: null } value)
            {
                target.Val = Convert(value, types[index], isValue: false);
            }
        }
    }

    private void WriteReturning(ReturningClause? returning)
    {
        if (returning is null)
        {
            return;
        }

        ImmutableArray<Node> values = [.. returning.Exprs.SelectMany(node => WithoutStar(node.ResTarget.Val)).Select(value => new Node { ResTarget = new() { Val = Convert(value, QueryAnalysis.Untyped, isValue: false) } })];
        Set(returning.Exprs, values);
        returning.Options.Clear();
    }

    private static void AddColumns(RepeatedField<Node> columns, RangeItem target, int count)
    {
        if (columns.Count > 0)
        {
            return;
        }

        for (var index = 0; index < Math.Min(count, target.Output.Columns.Length); index++)
        {
            columns.Add(new Node { ResTarget = new() { Name = target.NameOf(index) } });
        }
    }

    /// <summary>The types of the columns, without the length: PostgreSQL gives it to the value only when it writes the row.</summary>
    private ImmutableArray<string?> TypesOf(IEnumerable<Node> columns, RangeItem target) =>
    [
        .. columns.Select(node => node.ResTarget).Select(column => column.Indirection.Count > 0 || Enumerable.Range(0, target.Output.Columns.Length).Where(index => target.NameOf(index) == column.Name)
            .Select(index => target.Output.Columns[index].Type).FirstOrDefault() is not { } type ? null : _analysis.WithoutLength(type)),
    ];
}
