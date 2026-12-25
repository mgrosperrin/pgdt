using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using Google.Protobuf;
using Google.Protobuf.Collections;
using PGDT.Comparison.Normalization;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Queries;

/// <summary>
/// Writes a query in one way, whatever its author or PostgreSQL chose: each column says the place of its table in the
/// query and its own name there, and nothing has an alias any more. The result is only good to be compared.
/// </summary>
internal sealed partial class QueryCanonicalizer
{
    private readonly QueryAnalysis _analysis;
    private readonly Dictionary<string, string> _types = new(StringComparer.Ordinal);
    private readonly HashSet<IMessage> _done = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ColumnRef> _written = new(ReferenceEqualityComparer.Instance);

    // The rows that something only counts: the names of their columns do not matter.
    private readonly HashSet<ColumnRef> _isNameless = new(ReferenceEqualityComparer.Instance);

    private QueryCanonicalizer(QueryAnalysis analysis) => _analysis = analysis;

    /// <summary>Rewrites a query, which it changes.</summary>
    /// <returns>The query, the types of its columns, and whether all of it is understood.</returns>
    public static (IMessage Query, IReadOnlyDictionary<string, string> Types, bool IsCertain) Canonicalize(IMessage query, Model model, QueryParameters? parameters)
    {
        Simplify(query);
        var analysis = QueryAnalysis.Of(query, QuerySources.Of(model), parameters);
        var canonicalizer = new QueryCanonicalizer(analysis);
        canonicalizer.Visit(query);
        return (query, canonicalizer._types, analysis.IsCertain && analysis.Problems.Count == 0);
    }

    /// <summary><c>SELECT column1 FROM (VALUES (1)) "*VALUES*"</c> is only <c>VALUES (1)</c>.</summary>
    private static void Simplify(IMessage node)
    {
        if (!DeepRecursion.HasRoom)
        {
            DeepRecursion.Run(() =>
            {
                Simplify(node);
                return true;
            });
            return;
        }

        if (node is SelectStmt { FromClause: [{ RangeSubselect: { Lateral: false, Subquery.SelectStmt: { ValuesLists.Count: > 0 } values } from }] } query
            && values is { WithClause: null, SortClause.Count: 0, LimitCount: null, LimitOffset: null }
            && query is { WhereClause: null, HavingClause: null, GroupClause.Count: 0, WindowClause.Count: 0, DistinctClause.Count: 0, LockingClause.Count: 0 }
            && query.TargetList.Count == values.ValuesLists[0].List.Items.Count
            && query.TargetList.Index().All(item => item.Item.ResTarget.Val.ColumnRef is { } column && column.Fields[^1].String?.Sval == NameOf(from, item.Index)))
        {
            // What sorts the rows can have the names of either.
            for (var index = 0; index < query.TargetList.Count; index++)
            {
                foreach (var sort in query.SortClause.Select(sort => sort.SortBy))
                {
                    if (sort.Node.ColumnRef is { } column && column.Fields[^1].String?.Sval is { } name && (name == NameOf(from, index) || (column.Fields.Count == 1 && name == query.TargetList[index].ResTarget.Name)))
                    {
                        sort.Node = new() { AConst = new() { Ival = new() { Ival = index + 1 } } };
                    }
                }
            }

            query.TargetList.Clear();
            query.FromClause.Clear();
            query.ValuesLists.AddRange(values.ValuesLists);
        }

        foreach (var child in Children(node))
        {
            Simplify(child);
        }

        static string NameOf(RangeSubselect from, int index) => from.Alias?.Colnames.ElementAtOrDefault(index)?.String.Sval ?? string.Create(CultureInfo.InvariantCulture, $"column{index + 1}");
    }

    private static IEnumerable<IMessage> Children(IMessage node) => node.Descriptor.Fields.InFieldNumberOrder().Select(field => field.Accessor.GetValue(node)).SelectMany(value => value switch
    {
        IMessage message => [message],
        IList list => list.OfType<IMessage>().ToList(),
        _ => (IReadOnlyList<IMessage>)[],
    });

    /// <summary>Rewrites one query and those inside.</summary>
    /// <param name="query">The query.</param>
    /// <param name="types">The types that its results become, when something around decides.</param>
    private void Write(SelectStmt query, ImmutableArray<string?> types)
    {
        if (!DeepRecursion.HasRoom)
        {
            DeepRecursion.Run(() =>
            {
                Write(query, types);
                return true;
            });
            return;
        }

        if (!_done.Add(query) || !_analysis.Outputs.TryGetValue(query, out var output))
        {
            return;
        }

        types = types.IsDefault || types.Length != output.Columns.Length ? [.. output.Columns.Select(column => column.Type)] : types;
        WriteLocks(query);
        if (query.Larg is not null)
        {
            Visit(query.WithClause);
            Write(query.Larg, types);
            Write(query.Rarg, types);
            foreach (var sort in query.SortClause.Select(sort => sort.SortBy))
            {
                if (_analysis.Ordinals.TryGetValue(sort.Node, out var place))
                {
                    sort.Node = new() { AConst = new() { Ival = new() { Ival = place + 1 } } };
                }
            }
        }
        else if (query.ValuesLists.Count > 0)
        {
            foreach (var row in query.ValuesLists.Select(row => row.List.Items))
            {
                for (var index = 0; index < row.Count; index++)
                {
                    row[index] = Convert(row[index], index < types.Length ? types[index] : null, isValue: true);
                }
            }

            ReplacePlaces(query, output, place => new Node { ColumnRef = Symbol(_analysis.Items[query], place) });
        }
        else
        {
            WriteTargets(query, types);
        }

        foreach (var child in Children(query))
        {
            Visit(child);
        }

        WriteLimit(query);
        RemoveRepeated(query.SortClause);
        Set(query.GroupClause, SimplifyGroups(query.GroupClause));
        RemoveRepeated(query.DistinctClause);

        // DISTINCT ON (a, b) and DISTINCT ON (b, a) are the same, and PostgreSQL writes the order of ORDER BY.
        Set(query.DistinctClause, query.DistinctClause.OrderBy(node => SqlTree.Of(node).ToString(), StringComparer.Ordinal));
    }

    private static void Set(RepeatedField<Node> nodes, IEnumerable<Node> values)
    {
        ImmutableArray<Node> all = [.. values];
        nodes.Clear();
        nodes.AddRange(all);
    }

    /// <summary>What is there twice sorts nothing more, and PostgreSQL does not keep it.</summary>
    private static void RemoveRepeated(RepeatedField<Node> nodes)
    {
        var known = new HashSet<SqlTree>();
        for (var index = 0; index < nodes.Count; index++)
        {
            if (nodes[index].GroupingSet is null && !known.Add(SqlTree.Of(nodes[index].SortBy?.Node ?? nodes[index])))
            {
                nodes.RemoveAt(index--);
            }
        }
    }

    private void WriteTargets(SelectStmt query, ImmutableArray<string?> types)
    {
        ImmutableArray<Node> targets = [.. query.TargetList.SelectMany(target => WithoutStar(target.ResTarget.Val))];
        var isKnown = targets.Length == types.Length;
        targets = [.. targets.Select((target, index) => Convert(target, isKnown ? types[index] : null, isValue: false))];
        ReplacePlaces(query, null, place => targets[place]);
        query.TargetList.Clear();
        query.TargetList.AddRange(targets.Select(target => new Node { ResTarget = new() { Val = target } }));
    }

    /// <summary>The values that <c>t.*</c> or <c>(row).*</c> means, or only the value that is given.</summary>
    private IEnumerable<Node> WithoutStar(Node value) =>
        value.ColumnRef is { } column && _analysis.Stars.TryGetValue(column, out var star) ? star.Select(item => Write(item.Column.Use))
        : value.AIndirection is { } path && _analysis.Rows.TryGetValue(path, out var row) ? row.Parts.Select(part => part.Use is { } use ? Write(use)
            : new Node { AIndirection = new() { Arg = row.Row, Indirection = { ToNode(part.Column.Name) } } })
        : [value];

    /// <summary>PostgreSQL writes the expression that <c>ORDER BY 1</c> means.</summary>
    private void ReplacePlaces(SelectStmt query, QueryOutput? output, Func<int, Node> find)
    {
        _ = output;
        foreach (var sort in query.SortClause.Select(sort => sort.SortBy))
        {
            sort.Node = Replace(sort.Node);
        }

        for (var index = 0; index < query.DistinctClause.Count; index++)
        {
            query.DistinctClause[index] = Replace(query.DistinctClause[index]);
        }

        ReplaceIn(query.GroupClause);

        void ReplaceIn(IList<Node> nodes)
        {
            for (var index = 0; index < nodes.Count; index++)
            {
                if (nodes[index].GroupingSet is { } set)
                {
                    ReplaceIn(set.Content);
                }
                else if (nodes[index].RowExpr is { RowFormat: CoercionForm.CoerceImplicitCast } row)
                {
                    ReplaceIn(row.Args);
                }
                else
                {
                    nodes[index] = Replace(nodes[index]);
                }
            }
        }

        // The same node: it is rewritten once, and both places get the result.
        Node Replace(Node node) => _analysis.Ordinals.TryGetValue(node, out var place) ? find(place) : node;
    }

    /// <summary>
    /// <c>GROUP BY (a, b)</c> and <c>GROUP BY GROUPING SETS ((a, b))</c> are <c>GROUP BY a, b</c>. PostgreSQL also removes
    /// what is there twice.
    /// </summary>
    private static ImmutableArray<Node> SimplifyGroups(IEnumerable<Node> nodes)
    {
        ImmutableArray<Node> groups = [.. nodes.SelectMany(node => SimplifyGroup(node)).SelectMany(node => node.RowExpr is { RowFormat: CoercionForm.CoerceImplicitCast } row ? (IEnumerable<Node>)row.Args : [node])];
        ImmutableArray<Node> filled = [.. groups.Where(node => !IsEmpty(node))];
        var result = new RepeatedField<Node> { filled.IsEmpty ? groups.Take(1) : filled };
        RemoveRepeated(result);
        return [.. result];

        static bool IsEmpty(Node node) => node.GroupingSet is { Kind: GroupingSetKind.GroupingSetEmpty };
    }

    /// <summary>What one element means: several when it is a list of sets, which the ones around absorb.</summary>
    private static ImmutableArray<Node> SimplifyGroup(Node node)
    {
        if (node.RowExpr is { RowFormat: CoercionForm.CoerceImplicitCast } row)
        {
            RemoveRepeated(row.Args);
            return row.Args is [var only] ? [only] : [node];
        }

        if (node.GroupingSet is not { Kind: not GroupingSetKind.GroupingSetEmpty } set)
        {
            return [node];
        }

        var isList = set.Kind == GroupingSetKind.GroupingSetSets;
        Set(set.Content, set.Content.SelectMany(item => isList || item.GroupingSet is null ? SimplifyGroup(item) : [item]).SelectMany(item => isList && item.GroupingSet is { Kind: GroupingSetKind.GroupingSetSets } inside ? (IEnumerable<Node>)inside.Content : [item]));
        return isList && set.Content is [var single] ? [single] : [node];
    }

    /// <summary>A constant gets the type of its column.</summary>
    /// <param name="node">The value.</param>
    /// <param name="type">The type.</param>
    /// <param name="isValue">Whether it is in <c>VALUES</c>, which converts everything and not only texts.</param>
    private Node Convert(Node node, string? type, bool isValue)
    {
        var own = _analysis.TypeOf(node);
        var isText = own == QueryAnalysis.Untyped;
        if (isText ? type is null : !isValue || type is null || own is null || own == type)
        {
            return node;
        }

        return TypeCast(node, isText && type == QueryAnalysis.Untyped ? "text" : type!);
    }

    /// <summary>A text where PostgreSQL only accepts one type, which it writes.</summary>
    private static Node WithoutCast(Node node, string type) =>
        node.TypeCast is { Arg.AConst: { ValCase: A_Const.ValOneofCase.Sval } text, TypeName: { ArrayBounds.Count: 0, Names: [.., { String.Sval: { } name }] } } && name == type ? new() { AConst = text } : node;

    /// <summary><c>RANGE '1 day' PRECEDING</c> is an interval when the rows have the order of a date.</summary>
    private void WriteOffsets(WindowDef window)
    {
        if (window.OrderClause is [{ SortBy.Node: { } key }] && _analysis.TypeOf(key) is { } type && (type == "date" || type.StartsWith("time", StringComparison.Ordinal) || type.StartsWith("interval", StringComparison.Ordinal)))
        {
            (window.StartOffset, window.EndOffset) = (Write(window.StartOffset), Write(window.EndOffset));
        }

        static Node? Write(Node? offset) => offset?.AConst is { ValCase: A_Const.ValOneofCase.Sval } ? TypeCast(offset, "interval") : offset;
    }

    private static Node TypeCast(Node node, string type) => SqlTree.ParseNode($"NULL::{type}") is TypeCast { TypeName: { } name } ? new() { TypeCast = new() { Arg = node, TypeName = name } } : node;

    /// <summary>
    /// <c>FOR UPDATE</c> is about every table of the query, one by one. Names of tables mean nothing any more.
    /// </summary>
    private void WriteLocks(SelectStmt query)
    {
        if (query.LockingClause.Count == 0 || !_analysis.Visible.TryGetValue(query, out var visible))
        {
            return;
        }

        ImmutableArray<Node> locks =
        [
            .. from clause in query.LockingClause.Select(node => node.LockingClause)
               from item in visible.Where(item => item.Item.Relation is not null || item.Item.Node is RangeSubselect)
               where clause.LockedRels.Count == 0 || clause.LockedRels.Any(name => name.RangeVar.Relname == item.Name)
               orderby item.Item.Number
               select new Node
               {
                   LockingClause = new()
                   {
                       Strength = clause.Strength,
                       WaitPolicy = clause.WaitPolicy,
                       LockedRels = { new Node { RangeVar = new() { Relname = string.Create(CultureInfo.InvariantCulture, $"r{item.Item.Number}") } } },
                   },
               },
        ];
        query.LockingClause.Clear();
        query.LockingClause.AddRange(locks);
    }

    private static void WriteLimit(SelectStmt query)
    {
        // LIMIT ALL is no limit.
        if (query.LimitCount?.AConst is { Isnull: true })
        {
            query.LimitCount = null;
        }

        if (query.LimitOffset?.AConst is { ValCase: A_Const.ValOneofCase.Ival, Ival.Ival: 0 } or { Isnull: true })
        {
            query.LimitOffset = null;
        }

        if (query.LimitCount is null)
        {
            query.LimitOption = LimitOption.Default;
        }
    }

    private Node Write(ColumnUse use)
    {
        var symbol = new Node { ColumnRef = Symbol(use.Item, use.Index) };
        return use.ConvertedTo is { } type ? TypeCast(symbol, type) : symbol;
    }

    private ColumnRef Symbol(RangeItem item, int index)
    {
        var name = index switch
        {
            ColumnUse.WholeRow => item.Relation is not null || item.HasNamedType ? "*" : $"*({string.Join(", ", item.Output.Columns.Select(column => SqlIdentifier.Quote(column.Name)))})",
            _ when item.Relation is { } relation && index < relation.Output.Columns.Length => relation.Output.Columns[index].Name,
            _ => string.Create(CultureInfo.InvariantCulture, $"c{index}"),
        };
        return Symbol(item, name, index < 0 ? null : item.Output.Columns[index].Type);
    }

    private ColumnRef Symbol(RangeItem item, string name, string? type)
    {
        var symbol = string.Create(CultureInfo.InvariantCulture, $"r{item.Number}.{name}");
        if (type is not null)
        {
            _types[symbol] = type;
        }

        var column = new ColumnRef { Fields = { ToNode(symbol) } };
        _written.Add(column);
        return column;
    }

    private void Visit(IMessage? node)
    {
        if (node is null || !_done.Add(node))
        {
            return;
        }

        if (!DeepRecursion.HasRoom)
        {
            _done.Remove(node);
            DeepRecursion.Run(() =>
            {
                Visit(node);
                return true;
            });
            return;
        }

        switch (node)
        {
            case SelectStmt query:
                _done.Remove(query);
                Write(query, default);
                return;
            case InsertStmt insert:
                WriteInsert(insert);
                break;
            case UpdateStmt update:
                WriteAssignments(update.TargetList, _analysis.Items[update.Relation]);
                WriteReturning(update.ReturningClause);
                break;
            case DeleteStmt delete:
                WriteReturning(delete.ReturningClause);
                break;
            case MergeStmt merge:
                WriteMerge(merge);
                break;
            case Node wrapper:
                Replace(wrapper);
                break;
            case RangeVar table when _analysis.Items.TryGetValue(table, out var item):
                // PostgreSQL writes no schema for its own.
                var name = item.Relation?.Name;
                table.Schemaname = name is { Parts.Length: 2 } ? name.Parts[0] : table.Schemaname == "pg_catalog" ? "" : table.Schemaname;
                table.Alias = null;
                table.Relname = _analysis.CommonTables.TryGetValue(table, out var common) ? NameOf(common) : table.Relname;
                break;
            case RangeSubselect query:
                (query.Alias, query.Lateral) = (null, false);
                break;
            case RangeFunction function:
                (function.Alias, function.Lateral) = (null, false);
                if (function.Functions is [{ List.Items: { } only }])
                {
                    // ROWS FROM (f() AS (a int)) is f() AS (a int).
                    function.IsRowsfrom = false;
                    if (only is [_, { List: { } definitions }])
                    {
                        function.Coldeflist.AddRange(definitions.Items);
                        only[1] = new();
                    }
                }

                // Functions such as jsonb_to_record look for these names.
                foreach (var (index, definition) in function.Coldeflist.Index())
                {
                    definition.ColumnDef.Colname = _analysis.Items[function].Output.Columns[index].Name;
                }

                break;
            case RangeTableFunc table:
                (table.Alias, table.Lateral) = (null, false);
                table.Rowexpr = WithoutCast(table.Rowexpr, "text");
                foreach (var space in table.Namespaces.Select(space => space.ResTarget))
                {
                    space.Val = WithoutCast(space.Val, "text");
                }

                foreach (var column in table.Columns.Select(column => column.RangeTableFuncCol).Where(column => column.Colexpr is not null))
                {
                    column.Colexpr = WithoutCast(column.Colexpr, "text");
                }

                break;
            case JsonTable table:
                (table.Alias, table.Lateral) = (null, false);
                break;
            case JoinExpr join:
                WriteJoin(join);
                break;
            case CommonTableExpr table:
                table.Aliascolnames.Clear();
                table.Ctename = _analysis.CommonTables.TryGetValue(table, out var number) ? NameOf(number) : table.Ctename;
                break;
            case SortBy sort:
                WriteSort(sort);
                break;
            case SubLink { SubLinkType: SubLinkType.AnySublink, OperName: [{ String.Sval: "=" }] or [_, { String.Sval: "=" }] } link:
                link.OperName.Clear();
                break;
            case RowExpr row:
                Set(row.Args, row.Args.SelectMany(WithoutStar));
                break;
            case FuncCall { Funcname: [.., { String.Sval: "count" }], Args: [{ ColumnRef: { } counted }] }:
                _isNameless.Add(counted);
                break;
            case NullTest { Arg.ColumnRef: { } tested }:
                _isNameless.Add(tested);
                break;

            // The values of a list, or the same in an array.
            case FuncCall { FuncVariadic: true, Args: [.., { AArrayExpr: { Elements.Count: > 0 } list }] } call when !list.Elements.Any(element => element.AArrayExpr is not null):
                call.FuncVariadic = false;
                call.Args.RemoveAt(call.Args.Count - 1);
                call.Args.AddRange(list.Elements.Select(element => WithoutCast(element, "text")));
                break;

            // PostgreSQL writes a[1:2][1:1] for a[1:2][1].
            case A_Indirection path when path.Indirection.Any(item => item.AIndices is { IsSlice: true }):
                foreach (var place in path.Indirection.Select(item => item.AIndices).Where(item => item is { IsSlice: false }))
                {
                    (place.IsSlice, place.Lidx) = (true, new() { AConst = new() { Ival = new() { Ival = 1 } } });
                }

                break;
            case WindowDef { StartOffset: not null } or WindowDef { EndOffset: not null }:
                WriteOffsets((WindowDef)node);
                break;
            case XmlSerialize { Expr: { } serialized } xml:
                xml.Expr = WithoutCast(serialized, "xml");
                break;
            case XmlExpr xml:
                for (var index = 0; index < xml.Args.Count; index++)
                {
                    xml.Args[index] = WithoutCast(xml.Args[index], xml.Op == XmlExprOp.IsXmlconcat || (xml.Op == XmlExprOp.IsXmlroot && index == 0) ? "xml" : xml.Op == XmlExprOp.IsXmlelement ? "" : "text");
                }

                foreach (var value in xml.NamedArgs.Select(value => value.ResTarget).Where(value => value.Name.Length == 0 && value.Val.ColumnRef is not null))
                {
                    value.Name = value.Val.ColumnRef.Fields[^1].String?.Sval ?? "";
                }

                break;
        }

        foreach (var child in Children(node))
        {
            Visit(child);
        }

        switch (node)
        {
            case WindowDef window:
                RemoveRepeated(window.PartitionClause);
                RemoveRepeated(window.OrderClause);
                break;
            case FuncCall { AggWithinGroup: false } call:
                RemoveRepeated(call.AggOrder);
                break;
        }
    }

    /// <summary>Puts what is right in a place that can hold anything.</summary>
    private void Replace(Node wrapper)
    {
        switch (wrapper.NodeCase)
        {
            case Node.NodeOneofCase.ColumnRef when !_written.Contains(wrapper.ColumnRef) && _analysis.Uses.TryGetValue(wrapper.ColumnRef, out var use):
                Set(wrapper, use.Index == ColumnUse.SystemColumn ? new() { ColumnRef = Symbol(use.Item, wrapper.ColumnRef.Fields[^1].String.Sval, use.SystemType) }
                    : use.Index == ColumnUse.WholeRow && _isNameless.Contains(wrapper.ColumnRef) ? new() { ColumnRef = Symbol(use.Item, "*", null) }
                    : Write(use));
                break;
            case Node.NodeOneofCase.AIndirection when _analysis.Uses.TryGetValue(wrapper.AIndirection, out var field):
                Set(wrapper, Write(field));
                break;
            case Node.NodeOneofCase.AIndirection when _analysis.FirstParts.TryGetValue(wrapper.AIndirection, out var first):
                wrapper.AIndirection.Arg = Write(first);
                wrapper.AIndirection.Indirection.RemoveAt(0);
                break;

            // PostgreSQL says the type of a whole row.
            case Node.NodeOneofCase.TypeCast when wrapper.TypeCast is { Arg.ColumnRef: { } row, TypeName: { ArrayBounds.Count: 0 } type } && _analysis.Uses.TryGetValue(row, out var whole)
                && whole.Index == ColumnUse.WholeRow && new QualifiedName([.. type.Names.Select(part => part.String.Sval)]) is var name
                && (whole.Item.Relation is { } relation ? relation.Name.Equals(name) : !whole.Item.HasNamedType && name.Name == "record"):
                Set(wrapper, Write(whole));
                break;
        }
    }

    private static void Set(Node wrapper, Node value)
    {
        if (value.ColumnRef is { } column)
        {
            wrapper.ColumnRef = column;
        }
        else
        {
            wrapper.TypeCast = value.TypeCast;
        }
    }

    private void WriteJoin(JoinExpr join)
    {
        (join.Alias, join.JoinUsingAlias) = (null, null);
        if (_analysis.Merged.TryGetValue(join, out var merged) && (join.IsNatural || join.UsingClause.Count > 0))
        {
            join.IsNatural = false;
            join.UsingClause.Clear();
            join.UsingClause.AddRange(merged.Select(pair => ToNode($"{NameOf(pair.Left)}={NameOf(pair.Right)}")));
        }

        string? NameOf(ColumnUse? use) => use is null ? null : Symbol(use.Item, use.Index).Fields[0].String.Sval;
    }

    /// <summary>Only what is not usual.</summary>
    private static void WriteSort(SortBy sort)
    {
        if (sort is { SortbyDir: SortByDir.SortbyUsing, UseOp: [.., { String.Sval: "<" or ">" }] })
        {
            sort.SortbyDir = sort.UseOp[^1].String.Sval == "<" ? SortByDir.SortbyDefault : SortByDir.SortbyDesc;
            sort.UseOp.Clear();
        }

        sort.SortbyDir = sort.SortbyDir == SortByDir.SortbyAsc ? SortByDir.SortbyDefault : sort.SortbyDir;
        if (sort is { SortbyDir: SortByDir.SortbyDefault, SortbyNulls: SortByNulls.Last } or { SortbyDir: SortByDir.SortbyDesc, SortbyNulls: SortByNulls.First })
        {
            sort.SortbyNulls = SortByNulls.Default;
        }
    }

    private static string NameOf(int commonTable) => string.Create(CultureInfo.InvariantCulture, $"w{commonTable}");

    private static Node ToNode(string text) => new() { String = new() { Sval = text } };
}
