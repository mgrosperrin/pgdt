using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using Google.Protobuf;
using Google.Protobuf.Collections;
using PGDT.Comparison.Normalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Queries;

/// <summary>
/// Reads a query as PostgreSQL does: what each name means, the columns that it gives, and their types when they are
/// certain. It changes nothing. A name that nobody can know is not an error.
/// </summary>
internal sealed partial class QueryAnalysis
{
    /// <summary>The name of the columns that nothing else names.</summary>
    public const string NoName = "?column?";

    /// <summary>The rows that the condition of a trigger can use.</summary>
    internal const string OldRow = "old", NewRow = "new";

    internal const string Untyped = "unknown", Text = "text";

    // Every table has them, and the star does not show them.
    private static readonly ImmutableDictionary<string, string> SystemColumns = ImmutableDictionary.CreateRange<string, string>(
        [new("tableoid", "oid"), new("ctid", "tid"), new("xmin", "xid"), new("xmax", "xid"), new("cmin", "cid"), new("cmax", "cid")]);

    private readonly QuerySource _source;
    private readonly QueryParameters? _parameters;
    private readonly Dictionary<object, ColumnUse> _uses = new(ReferenceEqualityComparer.Instance);

    // t.f, where f is a function of the project.
    private readonly HashSet<ColumnRef> _calls = new(ReferenceEqualityComparer.Instance);
    private readonly List<(Node Value, string Type)> _assigned = [];
    private readonly Dictionary<object, ImmutableArray<(VisibleItem Item, VisibleColumn Column)>> _stars = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, (Node Row, ImmutableArray<(QueryColumn Column, ColumnUse? Use)> Parts)> _rows = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, ColumnUse> _firstParts = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, int> _ordinals = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, RangeItem> _items = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, QueryOutput> _outputs = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, CommonTable> _recursive = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, ImmutableArray<(string Name, ColumnUse? Left, ColumnUse? Right)>> _merged = new(ReferenceEqualityComparer.Instance);
    private readonly List<(DiagnosticDescriptor Descriptor, Message Message, int Location)> _problems = [];
    private static readonly QualifiedName Bit = new("pg_catalog", "bit");
    private static readonly QualifiedName Character = new("pg_catalog", "bpchar");
    private readonly Dictionary<object, ImmutableArray<VisibleItem>> _visible = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, int> _commonTables = new(ReferenceEqualityComparer.Instance);
    private int _count;
    private bool _isBeforeGroups;

    private QueryAnalysis(QuerySource source, QueryParameters? parameters)
    {
        _source = source;
        _parameters = parameters;
        Calls = new(source.Catalog, source.SearchPath, column => _uses.TryGetValue(column, out var use) ? use.Type : null, TypeOfOther);
    }

    /// <summary>The columns of the query.</summary>
    public QueryOutput Output { get; private set; } = QueryOutput.Unknown;

    /// <summary>The types of its expressions.</summary>
    public CallTypes Calls { get; }

    /// <summary>What is after <c>FROM</c>, everywhere in the statement, by what says it.</summary>
    public IReadOnlyDictionary<object, RangeItem> Items => _items;

    /// <summary>What each name of a column means, and each <c>(row).column</c>.</summary>
    public IReadOnlyDictionary<object, ColumnUse> Uses => _uses;

    /// <summary>The columns of each star.</summary>
    public IReadOnlyDictionary<object, ImmutableArray<(VisibleItem Item, VisibleColumn Column)>> Stars => _stars;

    /// <summary>The parts of each <c>(row).*</c>, with the row; and what each part means, when the row is the one of a table.</summary>
    public IReadOnlyDictionary<object, (Node Row, ImmutableArray<(QueryColumn Column, ColumnUse? Use)> Parts)> Rows => _rows;

    /// <summary>What the first name means in <c>(row).column.part</c> or in <c>(row).column[1]</c>.</summary>
    public IReadOnlyDictionary<object, ColumnUse> FirstParts => _firstParts;

    /// <summary>The places in the output that <c>ORDER BY</c>, <c>GROUP BY</c> and <c>DISTINCT ON</c> mean by a number or by a name, from 0.</summary>
    public IReadOnlyDictionary<object, int> Ordinals => _ordinals;

    /// <summary>The columns of each query of the statement.</summary>
    public IReadOnlyDictionary<object, QueryOutput> Outputs => _outputs;

    /// <summary>The columns on which each join with <c>USING</c> or <c>NATURAL</c> is made.</summary>
    public IReadOnlyDictionary<object, ImmutableArray<(string Name, ColumnUse? Left, ColumnUse? Right)>> Merged => _merged;

    /// <summary>What is after <c>FROM</c> in each query, with the names that it has there.</summary>
    public IReadOnlyDictionary<object, ImmutableArray<VisibleItem>> Visible => _visible;

    /// <summary>A number for each query of <c>WITH</c>, by what says it and by what reads it.</summary>
    public IReadOnlyDictionary<object, int> CommonTables => _commonTables;

    /// <summary>What PostgreSQL would refuse, for certain, with the place that the parser gives to the last name before it.</summary>
    public IReadOnlyList<(DiagnosticDescriptor Descriptor, Message Message, int Location)> Problems => _problems;

    /// <summary>The values that go in a column, with the type that a text has there.</summary>
    public IReadOnlyList<(Node Value, string Type)> Assigned => _assigned;

    /// <summary>Whether something could not be understood: another conclusion could be wrong too.</summary>
    public bool IsCertain { get; private set; } = true;

    /// <summary>Whether a number in the text gives the place of a parameter that there is, or that nobody knows.</summary>
    private QueryColumn? FindParameter(int number) => _parameters is not null && number >= 1 && number <= (_parameters.Count ?? _parameters.Columns.Length) ? _parameters.Columns[number - 1] : null;

    /// <summary>Reads a query.</summary>
    public static QueryAnalysis Of(SelectStmt query, QuerySource source) => Of(query, source, parameters: null);

    /// <summary>Reads a statement of the body of a function, which can also change data.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="source">What it can use.</param>
    /// <param name="parameters">What the function gives to it, or <see langword="null"/> outside a function.</param>
    public static QueryAnalysis Of(IMessage statement, QuerySource source, QueryParameters? parameters)
    {
        var analysis = new QueryAnalysis(source, parameters);
        analysis.Output = Final(analysis.ReadStatement(statement, analysis.ScopeOfParameters(), ImmutableDictionary<string, CommonTable>.Empty));
        List<Node> holders = analysis._calls.Count == 0 ? [] : [.. Routines.RoutineQueries.NodesOf(statement).OfType<Node>().Where(node => node.ColumnRef is { } column && analysis._calls.Contains(column))];
        if (holders.Count == 0)
        {
            return analysis;
        }

        // Written as calls, which can have a schema.
        foreach (var holder in holders)
        {
            var fields = holder.ColumnRef.Fields;
            holder.FuncCall = new() { Funcname = { fields[^1] }, Args = { new Node { ColumnRef = new() { Fields = { fields.SkipLast(1) }, Location = holder.ColumnRef.Location } } }, Location = holder.ColumnRef.Location };
        }

        return Of(statement, source, parameters);
    }

    /// <summary>Whether a statement gives rows, changes data or calls a procedure, so that this class can read it.</summary>
    public static bool CanRead(IMessage? statement) => statement is SelectStmt or InsertStmt or UpdateStmt or DeleteStmt or MergeStmt or CallStmt;

    /// <summary>The type of an expression with its length, as PostgreSQL writes it, or <see langword="null"/>.</summary>
    public string? TypeOf(Node? node) => node?.NodeCase switch
    {
        null => null,
        Node.NodeOneofCase.ColumnRef when _uses.TryGetValue(node.ColumnRef, out var use) && use.Index >= 0 => use.Type,
        Node.NodeOneofCase.AIndirection => TypeOf(node.AIndirection),
        Node.NodeOneofCase.TypeCast => Calls.Resolve(node.TypeCast.TypeName) is { } type ? Display(type, node.TypeCast.TypeName) : null,
        Node.NodeOneofCase.CollateClause => TypeOf(node.CollateClause.Arg),
        Node.NodeOneofCase.CoalesceExpr => Common(node.CoalesceExpr.Args, node),
        Node.NodeOneofCase.MinMaxExpr => Common(node.MinMaxExpr.Args, node),
        Node.NodeOneofCase.CaseExpr => Common([.. node.CaseExpr.Args.Select(when => when.CaseWhen.Result), node.CaseExpr.Defresult ?? new() { AConst = new() { Isnull = true } }], node),
        Node.NodeOneofCase.AArrayExpr when Common(node.AArrayExpr.Elements) is { } element && element != Untyped => Calls.ElementOf(Parse(element)) is null ? element + "[]" : element,

        // NULLIF gives its first value as it is, unless the comparison needs another type.
        Node.NodeOneofCase.AExpr when node.AExpr.Kind == A_Expr_Kind.AexprNullif && TypeOf(node.AExpr.Lexpr) is { } first && Calls.TypeOf(node) is { } result && result.Equals(Parse(first)) => first,
        Node.NodeOneofCase.SubLink when node.SubLink.SubLinkType == SubLinkType.ExprSublink => OutputOf(node.SubLink) is { Type: { } type } ? type == Untyped ? Text : type : null,
        Node.NodeOneofCase.SubLink when node.SubLink.SubLinkType == SubLinkType.ArraySublink && OutputOf(node.SubLink) is { Type: { } item } && item != Untyped => Calls.ElementOf(Parse(item)) is null ? item + "[]" : item,
        Node.NodeOneofCase.SqlvalueFunction when node.SqlvalueFunction.Typmod >= 0 && Display(Calls.TypeOf(node)) is { } moment =>
            moment.Insert(moment.IndexOf(" with", StringComparison.Ordinal), string.Create(CultureInfo.InvariantCulture, $"({node.SqlvalueFunction.Typmod})")),
        _ => Display(Calls.TypeOf(node)),
    };

    /// <summary>A name of type as PostgreSQL writes it.</summary>
    public string? Display(QualifiedName? type)
    {
        if (type is null)
        {
            return null;
        }

        return type.Name.StartsWith('_') && Calls.ElementOf(type) is { } element ? Display(element) + "[]"

            // bit alone is bit(1), and character is character(1).
            : type.Equals(Bit) ? "\"bit\"" : type.Equals(Character) ? "bpchar" : Catalogs.SqlTypeNames.ToDisplay(type);
    }

    private string Display(QualifiedName type, TypeName written)
    {
        // The length stays, and the name becomes complete.
        var complete = written.Clone();
        complete.ArrayBounds.Clear();
        complete.Names.Clear();
        var element = written.ArrayBounds.Count > 0 || type.Name.StartsWith('_') ? Calls.ElementOf(type) ?? type : type;
        complete.Names.AddRange(element.Parts.Select(ToNode));
        return (element.Equals(Bit) && written.Typmods.Count == 0 ? "\"bit\"" : SqlTree.NameOf(complete)) + (element.Equals(type) ? "" : "[]");
    }

    /// <summary>The type of several values, which only has a length when they all have the same.</summary>
    private string? Common(IReadOnlyCollection<Node> values, Node node)
    {
        // A constant gets the type of the others, but not its length.
        ImmutableArray<string?> types = [.. values.Select(TypeOf).Distinct()];
        return types is [{ } only] && only != Untyped ? only
            : types.Remove(Untyped) is [{ } known] ? WithoutLength(known)
            : Display(Calls.TypeOf(node));
    }

    /// <summary>The type of <c>(row).column</c>, <c>array[1]</c>, or several of these.</summary>
    private string? TypeOf(A_Indirection path)
    {
        if (_uses.TryGetValue(path, out var use))
        {
            return use.Type;
        }

        var isFirst = _firstParts.TryGetValue(path, out var first);
        var type = isFirst ? first!.Type : TypeOf(path.Arg);
        var parts = isFirst ? null : PartsOf(path.Arg)?.Select(part => part.Column);
        for (var index = isFirst ? 1 : 0; index < path.Indirection.Count && (type is not null || parts is not null); index++)
        {
            if (path.Indirection[index].AIndices is not null)
            {
                // a[1][2] is one element, and a[1:2][1] an array.
                var last = index;
                while (last + 1 < path.Indirection.Count && path.Indirection[last + 1].AIndices is not null)
                {
                    last++;
                }

                var isSlice = path.Indirection.Take(index..(last + 1)).Any(item => item.AIndices.IsSlice);
                type = Parse(type) is { } domain && Calls.BaseOf(domain) is var array && !array.Equals(domain) ? Display(array) : type;
                type = isSlice ? type : type?.EndsWith("[]", StringComparison.Ordinal) == true ? type[..^2] : Display(Calls.ElementOf(Parse(type)));
                index = last;
            }
            else
            {
                type = (parts ?? (Parse(type) is { } row ? _source.AttributesOf(Calls.BaseOf(row)) : [])).FirstOrDefault(part => part.Name == path.Indirection[index].String?.Sval)?.Type;
            }

            parts = null;
        }

        return type;
    }

    /// <summary>What a row has, or <see langword="null"/> when nobody knows or when it is not a row.</summary>
    private ImmutableArray<(QueryColumn Column, ColumnUse? Use)>? PartsOf(Node row)
    {
        if (row.ColumnRef is { } column && _uses.TryGetValue(column, out var use) && use.Index == ColumnUse.WholeRow)
        {
            return use.Item.Output.IsComplete ? [.. use.Item.Output.Columns.Select((part, index) => (part, (ColumnUse?)(use with { Index = index })))] : null;
        }

        ImmutableArray<QueryColumn> parts = Calls.TypeOf(row) is { } type ? _source.AttributesOf(Calls.BaseOf(type)) : [];
        if (parts.IsEmpty && row.FuncCall is not null && ReadFunction(row, null) is { Output: { IsComplete: true } output, IsValue: false })
        {
            parts = output.Columns;
        }

        return parts.IsEmpty ? null : [.. parts.Select(part => (part, (ColumnUse?)null))];
    }

    /// <summary>What is outside the statement: a column of a table comes before a parameter with the same name.</summary>
    private QueryScope? ScopeOfParameters()
    {
        if (_parameters is null)
        {
            return null;
        }

        if (_parameters.RowsOf is { } table)
        {
            return new(null, ImmutableDictionary<string, CommonTable>.Empty) { Items = [.. new[] { OldRow, NewRow }.Select((name, index) => RowOf(table, name, -1 - index))] };
        }

        var item = new RangeItem(0, _parameters) { Output = new([.. _parameters.Columns], IsComplete: true) };
        ParameterItem = item;
        var items = ImmutableArray.CreateBuilder<VisibleItem>();
        items.Add(new(item, _parameters.Name, [.. ColumnsOf(item).Where(column => column.Name.Length > 0)]));
        foreach (var (index, column) in _parameters.Columns.Index().Where(column => column.Item.Name.Length > 0))
        {
            // p.a is a part of the parameter p.
            if (_parameters.Rows.TryGetValue(column.Name, out var row))
            {
                var part = new RangeItem(0, column) { Output = row, Parameter = index + 1 };
                items.Add(new(part, column.Name, ColumnsOf(part), AreColumnsVisible: false) { FullName = new(_parameters.Name, column.Name) });
            }
            else if (Parse(column.Type) is { } type && _source.AttributesOf(Calls.BaseOf(type)) is { IsEmpty: false } parts)
            {
                var part = new RangeItem(0, column) { Output = new(parts, IsComplete: true), HasNamedType = true, Parameter = index + 1 };
                items.Add(new(part, column.Name, ColumnsOf(part), AreColumnsVisible: false) { FullName = new(_parameters.Name, column.Name) });
            }
            else if (Parse(column.Type) is not { } known || known.Name is "record" || (known.Parts[0] != "pg_catalog" && _source.Catalog.FindTypes(known).Items is [] or [{ Kind: Catalogs.CatalogTypeKind.Composite }, ..]))
            {
                items.Add(new(new(0, column) { Output = QueryOutput.Unknown, Parameter = index + 1 }, column.Name, [], AreColumnsVisible: false) { FullName = new(_parameters.Name, column.Name) });
            }
        }

        // PL/pgSQL also accepts the name of a block before the one of a variable.
        foreach (var label in _parameters.Labels)
        {
            items.Add(new(item, label, items[0].Columns, AreColumnsVisible: false));
            items.AddRange(items.Where(part => part.FullName is { } name && name.Parts[0] == _parameters.Name).ToList().Select(part => part with { Name = null, FullName = new(label, part.FullName!.Name) }));
        }

        return new(null, ImmutableDictionary<string, CommonTable>.Empty) { Items = items.ToImmutable() };
    }

    /// <summary>Whether every table has a column with this name.</summary>
    public static bool IsSystemColumn(string name) => SystemColumns.ContainsKey(name);

    private VisibleItem RowOf(QualifiedName table, string name, int number)
    {
        var relation = _source.FindRelation(table).Items is [var found, ..] ? found : null;
        var item = new RangeItem(number, name) { Relation = relation, HasNamedType = true, Output = relation?.Output ?? QueryOutput.Unknown };
        return new(item, name, ColumnsOf(item));
    }

    /// <summary>The parameters of the function, when the statement is in one. Its columns are the parameters.</summary>
    public RangeItem? ParameterItem { get; private set; }

    private QueryColumn? OutputOf(SubLink link) => link.Subselect?.SelectStmt is { } query && _outputs.TryGetValue(query, out var output) && output is { IsComplete: true, Columns: [var only] } ? only : null;

    /// <summary>What only the whole query tells about types.</summary>
    private QualifiedName? TypeOfOther(Node node) => node.NodeCase switch
    {
        Node.NodeOneofCase.SubLink => node.SubLink.SubLinkType switch
        {
            SubLinkType.ExprSublink => Parse(OutputOf(node.SubLink)?.Type),
            SubLinkType.ArraySublink => Parse(OutputOf(node.SubLink)?.Type) is { } element ? Calls.ArrayOf(element.Equals(CallTypes.Untyped) ? new("pg_catalog", Text) : element) : null,
            SubLinkType.ExistsSublink or SubLinkType.AnySublink or SubLinkType.AllSublink => new("pg_catalog", "bool"),
            _ => null,
        },
        Node.NodeOneofCase.ColumnRef => _uses.TryGetValue(node.ColumnRef, out var use) && use.Index == ColumnUse.WholeRow ? use.Item.Relation?.Name ?? (use.Item.HasNamedType ? null : new("pg_catalog", "record")) : null,
        Node.NodeOneofCase.AIndirection => Parse(TypeOf(node.AIndirection)),
        Node.NodeOneofCase.GroupingFunc => new("pg_catalog", "int4"),
        Node.NodeOneofCase.ParamRef => Parse(FindParameter(node.ParamRef.Number)?.Type),
        _ => null,
    };

    private QualifiedName? Parse(string? type) => type is null ? null : type == Untyped ? CallTypes.Untyped
        : SqlTree.ParseNode($"NULL::{type}") is TypeCast { TypeName: { } name } ? Calls.Resolve(name) : null;

    /// <summary>PostgreSQL makes a text of a constant whose type nothing gives.</summary>
    private static QueryOutput Final(QueryOutput output) => output.Columns.All(column => column.Type != Untyped) ? output
        : output with { Columns = [.. output.Columns.Select(column => column.Type == Untyped ? column with { Type = Text } : column)] };

    /// <summary>Adds a problem.</summary>
    /// <param name="descriptor">Its kind.</param>
    /// <param name="message">What it says.</param>
    /// <param name="location">The location of the node that it is about, or a negative number when it has none.</param>
    private void Report(DiagnosticDescriptor descriptor, Message message, int location) => _problems.Add((descriptor, message, location));

    private QueryOutput Read(SelectStmt query, QueryScope? outer, ImmutableDictionary<string, CommonTable> tables)
    {
        if (!DeepRecursion.HasRoom)
        {
            return ReadElsewhere(query, outer, tables);
        }

        var wasBeforeGroups = _isBeforeGroups;
        _isBeforeGroups = false;
        var scope = new QueryScope(outer, tables);
        if (query.WithClause is { } with)
        {
            ReadTables(with, scope);
        }

        var output = query.Op is SetOperation.SetopUnion or SetOperation.SetopIntersect or SetOperation.SetopExcept ? ReadSet(query, scope)
            : query.ValuesLists.Count > 0 ? ReadValues(query, scope)
            : ReadSelect(query, scope);
        _outputs[query] = output;
        _visible[query] = scope.Items;

        // PostgreSQL only accepts what does not change from row to row.
        var alone = new QueryScope(outer, scope.Tables);
        Visit(query.LimitCount, alone);
        Visit(query.LimitOffset, alone);
        _isBeforeGroups = wasBeforeGroups;
        return output;
    }

    private QueryOutput ReadElsewhere(SelectStmt query, QueryScope? outer, ImmutableDictionary<string, CommonTable> tables) => DeepRecursion.Run(() => Read(query, outer, tables));

    private void ReadTables(WithClause with, QueryScope scope)
    {
        ImmutableArray<CommonTable> tables = [.. with.Ctes.Select(node => new CommonTable(node.CommonTableExpr))];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            _commonTables[table.Node] = ++_count;
            if (!seen.Add(table.Node.Ctename))
            {
                Report(QueryProblems.RepeatedTable, QueryMessages.PGDT2037(table.Node.Ctename), table.Node.Location);
            }
        }

        if (with.Recursive)
        {
            // They see each other, whatever their order is.
            scope.Tables = scope.Tables.SetItems(tables.Select(table => KeyValuePair.Create(table.Node.Ctename, table)));
        }

        foreach (var table in tables)
        {
            table.Scope = new(scope.Outer, scope.Tables);
            if (!with.Recursive)
            {
                Read(table);
                scope.Tables = scope.Tables.SetItem(table.Node.Ctename, table);
            }
        }

        foreach (var table in tables)
        {
            Read(table);
        }
    }

    private void Read(CommonTable table)
    {
        if (table.Output is not null || table.IsBeingRead)
        {
            return;
        }

        var query = table.Node.Ctequery.Unwrap();
        if (!CanRead(query) || (_parameters is null && query is not SelectStmt))
        {
            Report(QueryProblems.NotQuery, QueryMessages.PGDT2044(table.Node.Ctename), table.Node.Location);
            table.Output = QueryOutput.Unknown;
            return;
        }

        table.IsBeingRead = true;
        _recursive[query!] = table;
        var output = WithAliases(Final(ReadStatement(query!, table.Scope!.Outer, table.Scope.Tables)), table.Node.Aliascolnames, table.Node.Ctename, table.Node.Location);
        if (table.Node.SearchClause is { } search)
        {
            output = output with { Columns = output.Columns.Add(new(search.SearchSeqColumn, null)) };
        }

        if (table.Node.CycleClause is { } cycle)
        {
            output = output with { Columns = output.Columns.Add(new(cycle.CycleMarkColumn, null)).Add(new(cycle.CyclePathColumn, null)) };
        }

        table.Output = output;
        table.IsBeingRead = false;
    }

    private QueryOutput ReadSet(SelectStmt query, QueryScope scope)
    {
        var left = Read(query.Larg, scope.Outer, scope.Tables);
        if (_recursive.TryGetValue(query, out var table) && table.Output is null)
        {
            // The first part decides the columns that the second one sees.
            table.Output = WithAliases(Final(left), table.Node.Aliascolnames, table.Node.Ctename, table.Node.Location);
        }

        var right = Read(query.Rarg, scope.Outer, scope.Tables);
        if (table is { IsBeingRead: true })
        {
            table.Output = null;
        }

        if (left.IsComplete && right.IsComplete && left.Columns.Length != right.Columns.Length)
        {
            Report(QueryProblems.DifferentCounts, QueryMessages.PGDT2038(left.Columns.Length, right.Columns.Length), -1);
            IsCertain = false;
            return left;
        }

        var output = !left.IsComplete || !right.IsComplete ? left with { Columns = [.. left.Columns.Select(column => column with { Type = null })], IsComplete = left.IsComplete || right.IsComplete }
            : left with { Columns = [.. left.Columns.Zip(right.Columns, (first, second) => first with { Type = Common(first.Type, second.Type) is var type && type == Untyped ? Text : type })] };
        if (!left.IsComplete && right.IsComplete)
        {
            // Their number is known, and not their names.
            output = QueryOutput.Unknown;
        }

        foreach (var sort in query.SortClause.Select(node => node.SortBy))
        {
            // Only the columns of the result.
            if (FindOrdinal(sort.Node, output) is { } place)
            {
                _ordinals[sort.Node] = place;
            }
            else if (output.IsComplete)
            {
                Report(QueryProblems.NotInOutput, QueryMessages.PGDT2042(PostgresSqlParser.Instance.Deparse(sort.Node.Unwrap()!)), ScriptPlaces.LocationOf(sort.Node.Unwrap()));
            }
        }

        return output;
    }

    /// <summary>The type of a column of two queries.</summary>
    private string? Common(string? left, string? right) => left == right ? left
        : left == Untyped ? WithoutLength(right)
        : right == Untyped ? WithoutLength(left)
        : left is null || right is null ? null
        : Display(Calls.CommonType([Parse(left), Parse(right)]));

    /// <summary>
    /// A constant gets the type of the other values, but not its length: they do not have the same any more. For the same
    /// reason, a domain gives the type under it.
    /// </summary>
    public string? WithoutLength(string? type) => Parse(type) is not { } name ? null
        : Calls.BaseOf(name) is var under && !under.Equals(name) ? Display(under)
        : type!.Contains('(', StringComparison.Ordinal) ? Display(name) : type;

    private QueryOutput ReadValues(SelectStmt query, QueryScope scope)
    {
        var rows = query.ValuesLists.Select(row => row.List.Items).ToList();
        foreach (var value in rows.SelectMany(row => row))
        {
            Visit(value, scope);
        }

        if (rows.Exists(row => row.Count != rows[0].Count))
        {
            Report(QueryProblems.DifferentCounts, QueryMessages.PGDT2038(rows[0].Count, rows.First(row => row.Count != rows[0].Count).Count), -1);
            IsCertain = false;
            return QueryOutput.Unknown;
        }

        var output = new QueryOutput([.. Enumerable.Range(0, rows[0].Count).Select(place => new QueryColumn(
            string.Create(CultureInfo.InvariantCulture, $"column{place + 1}"), Common([.. rows.Select(row => row[place])])))], IsComplete: true);
        var item = new RangeItem(++_count, query) { Output = Final(output) };
        _items[query] = item;
        scope.Items = [new(item, "*VALUES*", ColumnsOf(item))];
        ReadSort(query, scope, output);
        return output;
    }

    private string? Common(IReadOnlyCollection<Node> values)
    {
        ImmutableArray<string?> types = [.. values.Select(TypeOf).Distinct()];
        return types is [var only] ? only
            : types.Contains(null) ? null
            : types.Remove(Untyped) is [var other] ? WithoutLength(other)
            : Display(Calls.CommonType([.. values.Select(Calls.TypeOf)]));
    }

    private QueryOutput ReadSelect(SelectStmt query, QueryScope scope)
    {
        foreach (var node in query.FromClause)
        {
            // Each one sees those before it, if it says LATERAL.
            AddItems(scope, ReadItem(node, scope, scope.Items));
        }

        VisitBeforeGroups(query.WhereClause, scope);
        var output = ReadTargets(query.TargetList, scope);
        foreach (var node in query.GroupClause)
        {
            ReadGroup(node, scope, output);
        }

        Visit(query.HavingClause, scope);
        foreach (var node in query.WindowClause)
        {
            Visit(node, scope);
        }

        ReadSort(query, scope, output);
        return output;
    }

    private void ReadSort(SelectStmt query, QueryScope scope, QueryOutput output)
    {
        foreach (var node in query.SortClause.Select(node => node.SortBy.Node).Concat(query.DistinctClause.Where(node => node.NodeCase != Node.NodeOneofCase.None)))
        {
            ReadPlace(node, scope, output);
        }
    }

    private void ReadGroup(Node node, QueryScope scope, QueryOutput output)
    {
        if (node.GroupingSet is { } set)
        {
            foreach (var item in set.Content)
            {
                ReadGroup(item, scope, output);
            }

            return;
        }

        if (node.RowExpr is { RowFormat: CoercionForm.CoerceImplicitCast } row)
        {
            foreach (var item in row.Args)
            {
                ReadGroup(item, scope, output);
            }

            return;
        }

        // Here, a column of the tables comes before one of the result.
        if (node.ColumnRef is { Fields: [{ String.Sval: { } name }] } && Find(name, scope, onlyThis: true).IsFound)
        {
            Visit(node, scope);
            return;
        }

        ReadPlace(node, scope, output);
    }

    private void ReadPlace(Node node, QueryScope scope, QueryOutput output)
    {
        if (FindOrdinal(node, output) is { } place)
        {
            _ordinals[node] = place;
        }
        else if (node.AConst is { ValCase: A_Const.ValOneofCase.Ival })
        {
            if (output.IsComplete)
            {
                Report(QueryProblems.NotInOutput, QueryMessages.PGDT2042(PostgresSqlParser.Instance.Deparse(node.AConst)), node.AConst.Location);
            }
        }
        else
        {
            Visit(node, scope);
        }
    }

    /// <summary>The place in the result that a number or a name means.</summary>
    private static int? FindOrdinal(Node node, QueryOutput output)
    {
        if (node.AConst is { ValCase: A_Const.ValOneofCase.Ival, Isnull: false } number)
        {
            return output.IsComplete && number.Ival.Ival >= 1 && number.Ival.Ival <= output.Columns.Length ? number.Ival.Ival - 1 : null;
        }

        if (node.ColumnRef is not { Fields: [{ String.Sval: { } name }] })
        {
            return null;
        }

        for (var place = 0; place < output.Columns.Length; place++)
        {
            if (output.Columns[place].Name == name)
            {
                return place;
            }
        }

        return null;
    }

    private QueryOutput ReadTargets(IEnumerable<Node> targets, QueryScope scope)
    {
        var columns = ImmutableArray.CreateBuilder<QueryColumn>();
        var isComplete = true;
        foreach (var target in targets.Select(node => node.ResTarget))
        {
            if (target.Val.ColumnRef is { Fields: [.., { NodeCase: Node.NodeOneofCase.AStar }] } star)
            {
                if (FindStar(star, scope) is { } found)
                {
                    _stars[star] = found;
                    columns.AddRange(found.Select(item => new QueryColumn(item.Column.Name, item.Column.Use.Type)));
                }
                else
                {
                    isComplete = false;
                    IsCertain = false;
                }

                continue;
            }

            Visit(target.Val, scope);
            if (target.Val.AIndirection is { Indirection: [.., { NodeCase: Node.NodeOneofCase.AStar }] } row)
            {
                var parts = ReadRow(row);
                columns.AddRange(parts?.Select(part => part.Column) ?? []);
                isComplete &= parts is not null;
                continue;
            }

            columns.Add(new(target.Name.Length > 0 ? target.Name : NameOf(target.Val) ?? NoName, TypeOf(target.Val)));
        }

        return new(columns.ToImmutable(), isComplete);
    }

    /// <summary>Whether a row has a part. <c>(name).upper</c> is <c>upper(name)</c>, which nearly nobody writes.</summary>
    private bool HasPart(A_Indirection path, string name) => PartsOf(path.Arg) is { } parts && parts.Any(part => part.Column.Name == name);

    /// <summary>Finds what the star means in <c>(row).*</c>.</summary>
    private ImmutableArray<(QueryColumn Column, ColumnUse? Use)>? ReadRow(A_Indirection path)
    {
        var row = path.Arg;
        if (path.Indirection.Count > 1)
        {
            var before = new A_Indirection { Arg = path.Arg };
            before.Indirection.AddRange(path.Indirection.SkipLast(1));
            row = new() { AIndirection = before };
            if (_firstParts.TryGetValue(path, out var first))
            {
                (before.Indirection.Count == 1 ? _uses : _firstParts)[before] = first;
            }
        }

        var parts = PartsOf(row);
        if (parts is { } known)
        {
            _rows[path] = (row, known);
        }
        else
        {
            IsCertain = false;
        }

        return parts;
    }

    /// <summary>The name of a column that the query does not name (<c>FigureColname</c>).</summary>
    private static string? NameOf(Node node) => FindName(node).Name;

    /// <returns>The name, and whether something said it: the type of a cast is only used without anything better.</returns>
    private static (string? Name, bool IsGood) FindName(Node? node)
    {
        switch (node?.NodeCase)
        {
            case Node.NodeOneofCase.ColumnRef:
                return (node.ColumnRef.Fields.LastOrDefault(field => field.String is not null)?.String.Sval, true);
            case Node.NodeOneofCase.AIndirection:
                return node.AIndirection.Indirection.LastOrDefault(field => field.String is not null) is { } last ? (last.String.Sval, true) : FindName(node.AIndirection.Arg);
            case Node.NodeOneofCase.FuncCall:
                return (node.FuncCall.Funcname[^1].String.Sval, true);
            case Node.NodeOneofCase.AExpr when node.AExpr.Kind == A_Expr_Kind.AexprNullif:
                return ("nullif", true);
            case Node.NodeOneofCase.TypeCast:
                return FindName(node.TypeCast.Arg) is { IsGood: true } inside ? inside : (node.TypeCast.TypeName.Names[^1].String.Sval, false);
            case Node.NodeOneofCase.CollateClause:
                return FindName(node.CollateClause.Arg);
            case Node.NodeOneofCase.GroupingFunc:
                return ("grouping", true);
            case Node.NodeOneofCase.SubLink:
                return node.SubLink.SubLinkType switch
                {
                    SubLinkType.ExistsSublink => ("exists", true),
                    SubLinkType.ArraySublink => ("array", true),
                    SubLinkType.ExprSublink => (NameOfFirst(node.SubLink.Subselect.SelectStmt), true),
                    _ => (null, false),
                };
            case Node.NodeOneofCase.CaseExpr:
                return FindName(node.CaseExpr.Defresult) is { IsGood: true } other ? other : ("case", false);
            case Node.NodeOneofCase.AArrayExpr:
                return ("array", true);
            case Node.NodeOneofCase.RowExpr:
                return ("row", true);
            case Node.NodeOneofCase.CoalesceExpr:
                return ("coalesce", true);
            case Node.NodeOneofCase.MinMaxExpr:
                return (node.MinMaxExpr.Op == MinMaxOp.IsGreatest ? "greatest" : "least", true);
            case Node.NodeOneofCase.SqlvalueFunction:
                return (node.SqlvalueFunction.Op switch
                {
                    SQLValueFunctionOp.SvfopCurrentDate => "current_date",
                    SQLValueFunctionOp.SvfopCurrentTime or SQLValueFunctionOp.SvfopCurrentTimeN => "current_time",
                    SQLValueFunctionOp.SvfopCurrentTimestamp or SQLValueFunctionOp.SvfopCurrentTimestampN => "current_timestamp",
                    SQLValueFunctionOp.SvfopLocaltime or SQLValueFunctionOp.SvfopLocaltimeN => "localtime",
                    SQLValueFunctionOp.SvfopLocaltimestamp or SQLValueFunctionOp.SvfopLocaltimestampN => "localtimestamp",
                    SQLValueFunctionOp.SvfopCurrentRole => "current_role",
                    SQLValueFunctionOp.SvfopCurrentUser => "current_user",
                    SQLValueFunctionOp.SvfopUser => "user",
                    SQLValueFunctionOp.SvfopSessionUser => "session_user",
                    SQLValueFunctionOp.SvfopCurrentCatalog => "current_catalog",
                    _ => "current_schema",
                }, true);
            case Node.NodeOneofCase.XmlExpr:
                return (node.XmlExpr.Op switch
                {
                    XmlExprOp.IsXmlconcat => "xmlconcat",
                    XmlExprOp.IsXmlelement => "xmlelement",
                    XmlExprOp.IsXmlforest => "xmlforest",
                    XmlExprOp.IsXmlparse => "xmlparse",
                    XmlExprOp.IsXmlpi => "xmlpi",
                    XmlExprOp.IsXmlroot => "xmlroot",
                    XmlExprOp.IsXmlserialize => "xmlserialize",
                    _ => null,
                }, true);
            case Node.NodeOneofCase.XmlSerialize:
                return ("xmlserialize", true);
            case Node.NodeOneofCase.JsonParseExpr:
                return ("json", true);
            case Node.NodeOneofCase.JsonScalarExpr:
                return ("json_scalar", true);
            case Node.NodeOneofCase.JsonSerializeExpr:
                return ("json_serialize", true);
            case Node.NodeOneofCase.JsonObjectConstructor:
                return ("json_object", true);
            case Node.NodeOneofCase.JsonArrayConstructor or Node.NodeOneofCase.JsonArrayQueryConstructor:
                return ("json_array", true);
            case Node.NodeOneofCase.JsonObjectAgg:
                return ("json_objectagg", true);
            case Node.NodeOneofCase.JsonArrayAgg:
                return ("json_arrayagg", true);
            case Node.NodeOneofCase.JsonFuncExpr:
                return (node.JsonFuncExpr.Op switch
                {
                    JsonExprOp.JsonExistsOp => "json_exists",
                    JsonExprOp.JsonQueryOp => "json_query",
                    JsonExprOp.JsonValueOp => "json_value",
                    _ => null,
                }, true);
            default:
                return (null, false);
        }
    }

    private static string? NameOfFirst(SelectStmt query)
    {
        while (query.Larg is { } left)
        {
            query = left;
        }

        return query.ValuesLists.Count > 0 ? "column1"
            : query.TargetList.FirstOrDefault()?.ResTarget is { } target ? target.Name.Length > 0 ? target.Name : NameOf(target.Val)
            : null;
    }

    private void AddItems(QueryScope scope, ImmutableArray<VisibleItem> items)
    {
        foreach (var repeated in items.Where(item => item.Name is not null && scope.Items.Any(other => other.Name == item.Name && !AreTwoSchemas(other, item))))
        {
            Report(QueryProblems.RepeatedTable, QueryMessages.PGDT2037(repeated.Name!), ScriptPlaces.LocationOf(repeated.Item.Node as IMessage));
        }

        scope.Items = scope.Items.AddRange(items);
    }

    /// <summary>PostgreSQL accepts <c>a.t</c> and <c>b.t</c> together.</summary>
    private static bool AreTwoSchemas(VisibleItem left, VisibleItem right) => left.FullName is { } first && right.FullName is { } second && !first.Equals(second);

    private static ImmutableArray<VisibleColumn> ColumnsOf(RangeItem item) => [.. item.Output.Columns.Select((column, index) => new VisibleColumn(column.Name, new(item, index)))];

    /// <summary>Reads what is after <c>FROM</c>.</summary>
    /// <param name="node">An item of the list, or a side of a join.</param>
    /// <param name="scope">The query.</param>
    /// <param name="before">What a <c>LATERAL</c> item can use.</param>
    private ImmutableArray<VisibleItem> ReadItem(Node node, QueryScope scope, ImmutableArray<VisibleItem> before)
    {
        switch (node.NodeCase)
        {
            case Node.NodeOneofCase.RangeVar:
                return [ReadTable(node.RangeVar, scope)];
            case Node.NodeOneofCase.RangeTableSample:
                var sampled = ReadItem(node.RangeTableSample.Relation, scope, before);
                foreach (var argument in node.RangeTableSample.Args.Append(node.RangeTableSample.Repeatable))
                {
                    Visit(argument, Beside(scope, before));
                }

                return sampled;
            case Node.NodeOneofCase.RangeSubselect:
                var select = node.RangeSubselect;
                var number = ++_count;
                var output = Read(select.Subquery.SelectStmt, select.Lateral ? Beside(scope, before) : scope.Outer, scope.Tables);
                return [Add(select, number, WithAliases(Final(output), select.Alias?.Colnames, select.Alias?.Aliasname), select.Alias?.Aliasname)];
            case Node.NodeOneofCase.RangeFunction:
                return [ReadFunctions(node.RangeFunction, Beside(scope, before))];
            case Node.NodeOneofCase.JoinExpr:
                return ReadJoin(node.JoinExpr, scope, before);
            case Node.NodeOneofCase.RangeTableFunc:
                var table = node.RangeTableFunc;
                Visit(table, Beside(scope, before));
                return [Add(table, ++_count, WithAliases(new([.. table.Columns.Select(column => new QueryColumn(column.RangeTableFuncCol.Colname, column.RangeTableFuncCol.ForOrdinality ? "integer" : TypeOf(column.RangeTableFuncCol.TypeName)))], IsComplete: true), table.Alias?.Colnames, table.Alias?.Aliasname), table.Alias?.Aliasname ?? "xmltable")];
            case Node.NodeOneofCase.JsonTable:
                var json = node.JsonTable;
                Visit(json, Beside(scope, before));
                return [Add(json, ++_count, WithAliases(new([.. JsonColumns(json.Columns)], IsComplete: true), json.Alias?.Colnames, json.Alias?.Aliasname), json.Alias?.Aliasname ?? "json_table")];
            default:
                IsCertain = false;
                return [new(new(++_count, node) { Output = QueryOutput.Unknown }, null, [])];
        }
    }

    private IEnumerable<QueryColumn> JsonColumns(IEnumerable<Node> columns) => columns.Select(node => node.JsonTableColumn).SelectMany(column => column.Coltype switch
    {
        JsonTableColumnType.JtcNested => JsonColumns(column.Columns),
        JsonTableColumnType.JtcForOrdinality => [new(column.Name, "integer")],
        _ => [new(column.Name, TypeOf(column.TypeName))],
    });

    private string? TypeOf(TypeName? type) => type is not null && Calls.Resolve(type) is { } name ? Display(name, type) : null;

    /// <summary>What an item can use: the queries around, and what is before it.</summary>
    private static QueryScope Beside(QueryScope scope, ImmutableArray<VisibleItem> before) => new(scope.Outer, scope.Tables) { Items = before };

    private VisibleItem Add(object node, int number, QueryOutput output, string? name)
    {
        var item = new RangeItem(number, node) { Output = output };
        _items[node] = item;
        return new(item, name, ColumnsOf(item));
    }

    private QueryOutput WithAliases(QueryOutput output, RepeatedField<Node>? names, string? name, int location = -1)
    {
        if (names is null or { Count: 0 })
        {
            return output;
        }

        if (output.IsComplete && names.Count > output.Columns.Length)
        {
            Report(QueryProblems.TooManyAliases, QueryMessages.PGDT2039(name!, output.Columns.Length, names.Count), location);
        }

        return output with
        {
            Columns =
            [
                .. output.Columns.Select((column, index) => index < names.Count ? column with { Name = names[index].String.Sval } : column),
                .. output.IsComplete ? [] : names.Skip(output.Columns.Length).Select(alias => new QueryColumn(alias.String.Sval, null)),
            ],
        };
    }

    private VisibleItem ReadTable(RangeVar table, QueryScope scope)
    {
        var alias = table.Alias?.Aliasname;
        if (table.Schemaname.Length == 0 && scope.Tables.TryGetValue(table.Relname, out var common))
        {
            Read(common);
            _commonTables[table] = _commonTables[common.Node];
            IsCertain &= common.Output is { IsComplete: true };
            return Add(table, ++_count, WithAliases(common.Output ?? QueryOutput.Unknown, table.Alias?.Colnames, alias, table.Location), alias ?? table.Relname);
        }

        var name = table.Schemaname.Length == 0 ? new QualifiedName(table.Relname) : new(table.Schemaname, table.Relname);
        var answer = _source.FindRelation(name);
        if (answer.IsAbsent)
        {
            Report(ExpressionResolver.UnknownRelation, ExpressionMessages.PGDT2014(name), table.Location);
        }

        var relation = answer.Items.FirstOrDefault();
        IsCertain &= relation is { Output.IsComplete: true };
        var item = new RangeItem(++_count, table) { Relation = relation, Output = WithAliases(relation?.Output ?? QueryOutput.Unknown, table.Alias?.Colnames, alias, table.Location) };
        _items[table] = item;
        return new(item, alias ?? table.Relname, ColumnsOf(item)) { FullName = alias is null ? relation?.Name : null };
    }

    private VisibleItem ReadFunctions(RangeFunction range, QueryScope scope)
    {
        var columns = ImmutableArray.CreateBuilder<QueryColumn>();
        var isComplete = true;
        var (isValue, hasNamedType) = (false, false);
        var alias = range.Alias?.Aliasname;
        string? first = null;
        foreach (var part in range.Functions.Select(node => node.List.Items))
        {
            Visit(part[0], scope);
            var definitions = part.Count > 1 && part[1].List is { } list ? list.Items : range.Coldeflist;
            first ??= FindName(part[0]).Name;
            if (definitions.Count > 0)
            {
                columns.AddRange(definitions.Select(node => new QueryColumn(node.ColumnDef.Colname, TypeOf(node.ColumnDef.TypeName))));
                continue;
            }

            // unnest(a, b) is two functions side by side.
            ImmutableArray<Node> calls = part[0].FuncCall is { Funcname: [.., { String.Sval: "unnest" }], Args.Count: > 1 } several
                ? [.. several.Args.Select(argument => new Node { FuncCall = new() { Funcname = { several.Funcname }, Args = { argument }, Location = several.Location } })] : [part[0]];
            foreach (var call in calls)
            {
                var isOnly = calls.Length == 1 && range.Functions.Count == 1;
                (var output, isValue, hasNamedType) = ReadFunction(call, isOnly ? alias : null);
                (isValue, hasNamedType) = (isValue && isOnly && !range.Ordinality, hasNamedType && isOnly && !range.Ordinality);
                columns.AddRange(output.Columns);
                isComplete &= output.IsComplete;
            }
        }

        if (range.Ordinality && isComplete)
        {
            columns.Add(new("ordinality", "bigint"));
        }

        IsCertain &= isComplete;
        var item = new RangeItem(++_count, range) { Output = WithAliases(new(columns.ToImmutable(), isComplete), range.Alias?.Colnames, alias), IsValue = isValue, HasNamedType = hasNamedType };
        _items[range] = item;
        return new(item, alias ?? first, ColumnsOf(item));
    }

    /// <summary>What a function gives.</summary>
    /// <param name="call">The call.</param>
    /// <param name="alias">The name that the query gives to it, after <c>FROM</c>.</param>
    /// <returns>Its columns, whether it is only one value and not a row, and whether the row has a type with a name.</returns>
    private (QueryOutput Output, bool IsValue, bool HasNamedType) ReadFunction(Node call, string? alias)
    {
        if (call.FuncCall is not { } function)
        {
            return (new([new(alias ?? FindName(call).Name ?? NoName, TypeOf(call))], IsComplete: true), true, false);
        }

        var hasNamedType = false;

        var name = function.Funcname[^1].String.Sval;
        var candidates = Calls.FindRoutines(function);
        var chosen = Calls.Choose(candidates.Items, function.Args) ?? (candidates.Items is [var only] ? only : null);
        var outputs = (chosen is null ? candidates.Items : [chosen]).Select(routine =>
        {
            var given = routine.Arguments.Where(argument => argument.Mode is Catalogs.CatalogArgumentMode.Out or Catalogs.CatalogArgumentMode.InOut or Catalogs.CatalogArgumentMode.Table).ToList();
            if (given.Count > 1)
            {
                return new QueryOutput([.. given.Select((argument, index) => new QueryColumn(argument.Name ?? string.Create(CultureInfo.InvariantCulture, $"column{index + 1}"), Display(Calls.Actual(routine, argument.Type, function.Args))))], IsComplete: true);
            }

            if (routine.Returns is { } returned && (Calls.Actual(routine, returned, function.Args) ?? returned) is var type && _source.AttributesOf(Calls.BaseOf(type)) is { IsEmpty: false } attributes)
            {
                hasNamedType = true;
                return new(attributes, IsComplete: true);
            }

            return routine.Returns is null or { Name: "record" } || (routine.Returns.Name.StartsWith("any", StringComparison.Ordinal) && Calls.Actual(routine, routine.Returns, function.Args) is null)
                || _source.Catalog.FindTypes(routine.Returns).Items is [{ Kind: Catalogs.CatalogTypeKind.Composite }, ..]
                ? QueryOutput.Unknown
                : new([new(given is [{ Name: { } own }] ? own : alias ?? name, Display(Calls.Actual(routine, routine.Returns, function.Args)))], IsComplete: true);
        }).ToList();
        if (candidates.IsFound && candidates.Items.All(routine => routine.Returns is { Name: "record" } && !routine.Arguments.Any(argument => argument.Mode is not (Catalogs.CatalogArgumentMode.In or Catalogs.CatalogArgumentMode.Variadic))))
        {
            Report(QueryProblems.NoColumns, QueryMessages.PGDT2046(name), function.Location);
        }

        var output = !candidates.IsFound ? QueryOutput.Unknown
            : outputs.TrueForAll(output => output.IsComplete && output.Columns.Select(column => column.Name).SequenceEqual(outputs[0].Columns.Select(column => column.Name)))
                ? outputs[0] with { Columns = [.. outputs[0].Columns.Select((column, index) => outputs.TrueForAll(output => output.Columns[index].Type == column.Type) ? column : column with { Type = null })] }
                : QueryOutput.Unknown;
        return (output, output is { IsComplete: true, Columns.Length: 1 } && !hasNamedType, hasNamedType);
    }

    private ImmutableArray<VisibleItem> ReadJoin(JoinExpr join, QueryScope scope, ImmutableArray<VisibleItem> before)
    {
        var left = ReadItem(join.Larg, scope, before);
        var right = ReadItem(join.Rarg, scope, before.AddRange(left));
        var inside = new QueryScope(scope.Outer, scope.Tables) { Items = left };
        AddItems(inside, right);
        VisibleColumn[] leftColumns = [.. left.Where(item => item.AreColumnsVisible).SelectMany(item => item.Columns)], rightColumns = [.. right.Where(item => item.AreColumnsVisible).SelectMany(item => item.Columns)];
        var isComplete = left.Concat(right).Where(item => item.AreColumnsVisible).All(item => item.Item.Output.IsComplete);
        ImmutableArray<string> names = join.IsNatural ? [.. leftColumns.Select(column => column.Name).Where(name => Array.Exists(rightColumns, other => other.Name == name)).Distinct()]
            : [.. join.UsingClause.Select(name => name.String.Sval)];
        if (join.IsNatural || join.UsingClause.Count > 0)
        {
            IsCertain &= isComplete;
        }

        var number = ++_count;
        var pairs = ImmutableArray.CreateBuilder<(string Name, ColumnUse? Left, ColumnUse? Right)>();
        var merged = new List<(QueryColumn Column, Func<RangeItem, int, ColumnUse> Use)>();
        foreach (var name in names)
        {
            var (first, second) = (FindIn(name, left, leftColumns), FindIn(name, right, rightColumns));
            pairs.Add((name, first?.Use, second?.Use));
            if (first is null || second is null)
            {
                merged.Add((new(name, null), (item, index) => new(item, index)));
                continue;
            }

            var type = Common(first.Use.Type, second.Use.Type);
            merged.Add((new(name, type), (item, index) => join.Jointype switch
            {
                JoinType.JoinFull => new(item, index),
                _ when type is null && first.Use.Type != second.Use.Type => new(item, index),
                JoinType.JoinRight => Converted(second.Use, type),
                JoinType.JoinLeft => Converted(first.Use, type),
                _ => first.Use.Type == type ? first.Use : second.Use.Type == type ? second.Use : Converted(first.Use, type),
            }));
        }

        _merged[join] = pairs.ToImmutable();
        VisibleColumn[] others = [.. leftColumns.Concat(rightColumns).Where(column => !names.Contains(column.Name))];
        var output = WithAliases(
            new([.. merged.Select(item => item.Column), .. others.Select(column => new QueryColumn(column.Name, column.Use.Type))], isComplete), join.Alias?.Colnames, join.Alias?.Aliasname);
        var result = new RangeItem(number, join) { Output = output };
        _items[join] = result;
        VisitBeforeGroups(join.Quals, inside);

        // Without a name of its own, a join only says which columns are the same.
        ImmutableArray<ColumnUse> uses = join.Alias is null ? [.. merged.Select((item, index) => item.Use(result, index)), .. others.Select(column => column.Use)] : [.. output.Columns.Select((_, index) => new ColumnUse(result, index))];
        var visible = new VisibleItem(result, join.Alias?.Aliasname, [.. output.Columns.Zip(uses, (column, use) => new VisibleColumn(column.Name, use))]);
        return join.Alias is not null ? [visible]
            : [.. inside.Items.Select(item => item with { AreColumnsVisible = false }), .. join.JoinUsingAlias is { } common ? [visible with { Name = common.Aliasname, Columns = visible.Columns[..names.Length], AreColumnsVisible = false }] : Array.Empty<VisibleItem>(), visible];

        static ColumnUse Converted(ColumnUse use, string? type) => type is null || use.Type == type ? use : use with { ConvertedTo = type };

        VisibleColumn? FindIn(string name, ImmutableArray<VisibleItem> side, VisibleColumn[] columns)
        {
            VisibleColumn[] found = [.. columns.Where(column => column.Name == name)];
            if (found.Length > 1)
            {
                Report(QueryProblems.Ambiguous, QueryMessages.PGDT2035(name), -1);
            }
            else if (found.Length == 0 && side.Where(item => item.AreColumnsVisible).All(item => item.Item.Output.IsComplete))
            {
                Report(QueryProblems.UnknownColumn, QueryMessages.PGDT2036(name), -1);
            }

            return found.FirstOrDefault();
        }
    }

    /// <summary>The columns of <c>*</c> or of <c>t.*</c>, or <see langword="null"/> when nobody knows them.</summary>
    private ImmutableArray<(VisibleItem Item, VisibleColumn Column)>? FindStar(ColumnRef star, QueryScope scope)
    {
        if (star.Fields.Count == 1)
        {
            var visible = scope.Items.Where(item => item.AreColumnsVisible).ToList();
            if (visible.Count == 0)
            {
                Report(QueryProblems.NoTable, QueryMessages.PGDT2043(), star.Location);
            }

            return visible.TrueForAll(item => item.Item.Output.IsComplete) ? [.. visible.SelectMany(item => item.Columns.Select(column => (item, column)))] : null;
        }

        var name = new QualifiedName([.. star.Fields.SkipLast(1).Select(field => field.String.Sval)]);
        if (FindItem(name, scope) is not { } found)
        {
            Report(QueryProblems.UnknownTable, QueryMessages.PGDT2045(name), star.Location);
            return null;
        }

        return found.Item.Output.IsComplete ? [.. found.Columns.Select(column => (found, column))] : null;
    }

    private static VisibleItem? FindItem(QualifiedName name, QueryScope scope) => scope.Chain()
        .Select(level => level.Items.FirstOrDefault(item => name.Parts.Length == 1 ? item.Name == name.Name : name.Equals(item.FullName))).FirstOrDefault(found => found is not null);

    /// <summary>What a name alone means.</summary>
    /// <returns>Whether something has the name; without a use when it is not certain, or when several have it.</returns>
    private (bool IsFound, ColumnUse? Use, bool IsAmbiguous) Find(string name, QueryScope scope, bool onlyThis = false)
    {
        foreach (var level in onlyThis ? [scope] : scope.Chain())
        {
            var visible = level.Items.Where(item => item.AreColumnsVisible).ToList();
            ImmutableArray<ColumnUse> found = [.. visible.SelectMany(item => item.Columns).Where(column => column.Name == name).Select(column => column.Use)];
            if (!found.IsEmpty)
            {
                return (true, found.Length == 1 ? found[0] : null, found.Length > 1);
            }

            if (!visible.TrueForAll(item => item.Item.Output.IsComplete))
            {
                IsCertain = false;
                return (!onlyThis, null, false);
            }

            if (SystemColumns.TryGetValue(name, out var type) && level.Items.FirstOrDefault(item => item.Item.Relation is not null) is { } table)
            {
                return (true, new(table.Item, ColumnUse.SystemColumn) { SystemType = type }, false);
            }
        }

        return default;
    }

    private void Read(ColumnRef column, QueryScope scope)
    {
        ImmutableArray<string> parts = [.. column.Fields.Where(field => field.String is not null).Select(field => field.String.Sval)];
        if (column.Fields[^1].NodeCase == Node.NodeOneofCase.AStar)
        {
            // t.* as a value, such as in count(t.*).
            if (parts.Length > 0 && FindItem(new([.. parts]), scope) is { } row)
            {
                _uses[column] = ColumnUse.OfRow(row.Item);
            }

            return;
        }

        if (parts.Length == 1)
        {
            var (isFound, use, isAmbiguous) = Find(parts[0], scope);
            if (use is not null)
            {
                _uses[column] = use;
            }
            else if (isAmbiguous)
            {
                Report(QueryProblems.Ambiguous, QueryMessages.PGDT2035(parts[0]), column.Location);
            }
            else if (!isFound && FindItem(new(parts[0]), scope) is { } table)
            {
                _uses[column] = ColumnUse.OfRow(table.Item);
            }
            else if (!isFound)
            {
                Report(QueryProblems.UnknownColumn, QueryMessages.PGDT2036(parts[0]), column.Location);
            }

            return;
        }

        var qualifier = new QualifiedName([.. parts[..^1]]);
        if (FindItem(qualifier, scope) is not { } item)
        {
            Report(QueryProblems.UnknownTable, QueryMessages.PGDT2045(qualifier), column.Location);
            return;
        }

        ImmutableArray<VisibleColumn> found = [.. item.Columns.Where(visible => visible.Name == parts[^1])];
        if (found is [var only])
        {
            _uses[column] = only.Use;
        }
        else if (found.Length > 1)
        {
            Report(QueryProblems.Ambiguous, QueryMessages.PGDT2035(new QualifiedName([.. parts]).ToString()), column.Location);
        }
        else if (SystemColumns.TryGetValue(parts[^1], out var type) && item.Item.Relation is not null)
        {
            _uses[column] = new(item.Item, ColumnUse.SystemColumn) { SystemType = type };
        }
        else if (!item.Item.Output.IsComplete)
        {
            IsCertain = false;
        }
        else if (FindParameter(qualifier, parts[^1]) is { } parameter)
        {
            // The function has the name of the table: PostgreSQL then looks for its arguments.
            _uses[column] = parameter;
        }
        else if (Calls.IsKnownFunction(parts[^1]))
        {
            // t.f is f(t), which nearly nobody writes.
            IsCertain = false;
            if (Calls.IsOwnFunction(parts[^1]))
            {
                _calls.Add(column);
            }
        }
        else
        {
            Report(QueryProblems.UnknownColumn, QueryMessages.PGDT2036(new QualifiedName([.. parts]).ToString()), column.Location);
        }
    }

    private ColumnUse? FindParameter(QualifiedName function, string name) =>
        ParameterItem is { } item && _parameters is not null && function.Parts.Length == 1 && function.Name == _parameters.Name
            && ColumnsOf(item).Where(column => column.Name == name).ToList() is [var only] ? only.Use : null;

    /// <summary>A condition on the rows, which has no groups yet.</summary>
    private void VisitBeforeGroups(Node? condition, QueryScope scope)
    {
        _isBeforeGroups = true;
        Visit(condition, scope);
        _isBeforeGroups = false;
    }

    /// <summary>An aggregate of the columns of another query, around this one, is computed there.</summary>
    private void CheckAggregate(FuncCall call, QueryScope scope)
    {
        if (call.Over is null && (Calls.FindRoutines(call) is not { IsFound: true, IsComplete: true } found || !found.Items.All(item => item.Kind == Catalogs.CatalogRoutineKind.Aggregate)))
        {
            return;
        }

        var here = scope.Items.Select(item => item.Item).ToHashSet();
        if (ColumnsIn(call).All(column => _uses.TryGetValue(column, out var use) && here.Contains(use.Item)))
        {
            Report(QueryProblems.EarlyAggregate, QueryMessages.PGDT2041(call.Funcname[^1].String.Sval), call.Location);
        }
    }

    private static IEnumerable<ColumnRef> ColumnsIn(IMessage node)
    {
        var next = new Stack<IMessage>([node]);
        while (next.TryPop(out var message))
        {
            if (message is ColumnRef column)
            {
                yield return column;
            }

            foreach (var value in message.Descriptor.Fields.InFieldNumberOrder().Select(field => field.Accessor.GetValue(message)))
            {
                foreach (var child in value is IMessage single ? [single] : value is IList list ? list.OfType<IMessage>() : [])
                {
                    next.Push(child);
                }
            }
        }
    }

    private void Visit(IMessage? node, QueryScope scope)
    {
        if (!DeepRecursion.HasRoom)
        {
            DeepRecursion.Run(() =>
            {
                Visit(node, scope);
                return true;
            });
            return;
        }

        switch (node)
        {
            case null:
                return;
            case Node wrapper:
                Visit(wrapper.Unwrap(), scope);
                return;
            case ColumnRef column:
                Read(column, scope);
                return;
            case RowExpr row:
                // ROW(t.*) has the columns of t.
                foreach (var star in row.Args.Select(argument => argument.ColumnRef).Where(argument => argument?.Fields is [.., { NodeCase: Node.NodeOneofCase.AStar }]))
                {
                    if (FindStar(star, scope) is { } columns)
                    {
                        _stars[star] = columns;
                    }
                    else
                    {
                        IsCertain = false;
                    }
                }

                break;
            case JsonFuncExpr or JsonObjectConstructor or JsonArrayConstructor or JsonObjectAgg or JsonArrayAgg or JsonTable:
                // PostgreSQL writes their usual clauses, which a script leaves out.
                IsCertain = false;
                break;
            case SelectStmt query:
                Read(query, scope, scope.Tables);
                return;
            case ParamRef parameter when _parameters is not null:
                if (FindParameter(parameter.Number) is null)
                {
                    Report(QueryProblems.UnknownParameter, QueryMessages.PGDT2062(parameter.Number, _parameters.Count ?? _parameters.Columns.Length), parameter.Location);
                }

                return;
            case A_Indirection { Arg.ColumnRef: { } whole, Indirection: [{ String.Sval: { } name }, ..] } path:
                Read(whole, scope);
                if (_uses.TryGetValue(whole, out var use) && use.Index == ColumnUse.WholeRow)
                {
                    for (var index = 0; index < use.Item.Output.Columns.Length; index++)
                    {
                        if (use.Item.Output.Columns[index].Name == name)
                        {
                            (path.Indirection.Count == 1 ? _uses : _firstParts)[path] = use with { Index = index };
                        }
                    }

                }

                IsCertain &= HasPart(path, name);

                foreach (var part in path.Indirection)
                {
                    Visit(part, scope);
                }

                return;
        }

        foreach (var field in node.Descriptor.Fields.InFieldNumberOrder())
        {
            switch (field.Accessor.GetValue(node))
            {
                case IMessage message:
                    Visit(message, scope);
                    break;
                case IList list:
                    foreach (var child in list.OfType<IMessage>())
                    {
                        Visit(child, scope);
                    }

                    break;
            }
        }

        if (node is A_Indirection { Indirection: [{ String.Sval: { } first }, ..] } parts)
        {
            IsCertain &= HasPart(parts, first);
        }

        if (node is RowExpr values)
        {
            foreach (var star in values.Args.Select(argument => argument.AIndirection).Where(argument => argument?.Indirection is [.., { NodeCase: Node.NodeOneofCase.AStar }]))
            {
                ReadRow(star);
            }
        }

        if (_isBeforeGroups && node is FuncCall call)
        {
            CheckAggregate(call, scope);
        }
    }

    private static Node ToNode(string text) => new() { String = new() { Sval = text } };
}
