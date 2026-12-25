using System.Collections.Immutable;
using PGDT.Core.Modeling;

namespace PGDT.LanguageServer.Editing;

/// <summary>A column that a statement can use.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Id">The element, when the project has it.</param>
internal sealed record ScopeColumn(string Name, ElementId? Id = null);

/// <summary>A table, or what stands for one, that a statement reads or changes.</summary>
/// <param name="Alias">The name that the statement gives to it.</param>
/// <param name="Name">Its name, or nothing for a query between parentheses.</param>
/// <param name="Start">The first word of the name.</param>
/// <param name="Next">After the name.</param>
/// <param name="Level">The parentheses around it.</param>
/// <param name="Part">Which of the queries that <c>UNION</c> links.</param>
/// <param name="Query">The parentheses with the query that gives its rows.</param>
internal sealed record ScopeRelation(string? Alias, ImmutableArray<string> Name, int Start, int Next, ScopeLevel Level, int Part, ScopeLevel? Query);

/// <summary>What is between two parentheses.</summary>
/// <param name="Parent">What is around.</param>
/// <param name="Start">The first word inside.</param>
internal sealed record ScopeLevel(ScopeLevel? Parent, int Start)
{
    public int End { get; set; }

    /// <summary>The words that link several queries.</summary>
    public List<int> Cuts { get; } = [];

    public int PartOf(int index) => Cuts.Count(cut => cut < index);
}

/// <summary>The tables of a statement, and which of them a place sees.</summary>
internal sealed class QueryScope
{
    private readonly Cursor _cursor;
    private readonly Func<ImmutableArray<string>, ImmutableArray<ScopeColumn>?> _columnsOf;
    private readonly List<ScopeRelation> _relations = [];
    private readonly Dictionary<int, ScopeLevel> _levels = [];
    private readonly Dictionary<string, (ScopeLevel Query, ImmutableArray<string> Columns)> _withQueries = new(StringComparer.Ordinal);
    private readonly ScopeLevel _here;

    /// <param name="cursor">The statement.</param>
    /// <param name="columnsOf">Finds the columns of a relation from its name.</param>
    public QueryScope(Cursor cursor, Func<ImmutableArray<string>, ImmutableArray<ScopeColumn>?> columnsOf)
    {
        (_cursor, _columnsOf) = (cursor, columnsOf);
        var level = new ScopeLevel(null, cursor.First);
        var here = level;
        for (var index = cursor.First; index < cursor.End; index++)
        {
            here = index == cursor.Index ? level : here;
            _levels[index] = level;
            if (cursor.IsSymbol(index, "("))
            {
                level = new(level, index + 1);
            }
            else if (cursor.IsSymbol(index, ")") && level.Parent is { } parent)
            {
                level.End = index;
                level = parent;
            }
            else if (cursor.IsOneOf(index, "UNION", "INTERSECT", "EXCEPT"))
            {
                level.Cuts.Add(index);
            }
        }

        _here = cursor.Index >= cursor.End ? level : here;
        for (var open = level; open is not null; open = open.Parent)
        {
            open.End = cursor.End;
        }

        FindWithQueries();
        for (var index = cursor.First; index < cursor.End; index++)
        {
            // What the user writes now is not a table yet.
            if (index != cursor.Index && NameStart(index) && IsRelationExpected(index))
            {
                AddRelation(index);
            }
            else if (cursor.IsSymbol(index, "(") && IsRelationExpected(index))
            {
                AddQuery(index);
            }
        }
    }

    /// <summary>The queries of <c>WITH</c>.</summary>
    public IEnumerable<string> WithQueries => _withQueries.Keys;

    /// <summary>The tables that the place sees, the nearest first.</summary>
    public IEnumerable<ScopeRelation> Visible
    {
        get
        {
            for (var (level, index) = (_here, _cursor.Index); level is not null; (index, level) = (level.Start - 1, level.Parent))
            {
                foreach (var relation in _relations.Where(relation => relation.Level == level && relation.Part == level.PartOf(index)))
                {
                    yield return relation;
                }
            }
        }
    }

    /// <summary>The place of the parenthesis around the cursor, or -1.</summary>
    public int Opening => _here.Start == _cursor.First && _here.Parent is null ? -1 : _here.Start - 1;

    /// <summary>How many parentheses are around the cursor.</summary>
    public int Depth
    {
        get
        {
            var depth = 0;
            for (var level = _here.Parent; level is not null; level = level.Parent)
            {
                depth++;
            }

            return depth;
        }
    }

    /// <summary>Whether two words have the same parentheses around them.</summary>
    public bool IsHere(int index) => _levels.GetValueOrDefault(index) == _here;

    /// <summary>The relation whose name ends just before a word.</summary>
    public ScopeRelation? EndingAt(int next) => _relations.FirstOrDefault(relation => relation.Next == next);

    /// <summary>The columns of a relation of the statement.</summary>
    public ImmutableArray<ScopeColumn> ColumnsOf(ScopeRelation relation) => ColumnsOf(relation, 0);

    /// <summary>Whether the words before a place call for a table.</summary>
    public bool IsRelationExpected(int index)
    {
        var before = index - 1;
        if (_cursor.IsOneOf(before, "ONLY", "LATERAL"))
        {
            before--;
        }

        var level = _levels.GetValueOrDefault(index) ?? _here;
        if (_cursor.IsSymbol(before, ","))
        {
            // In a list of tables, and not in the columns that a clause has.
            for (var clause = before - 1; clause >= level.Start; clause--)
            {
                if (_levels.GetValueOrDefault(clause) != level)
                {
                    continue;
                }

                if (_cursor.IsOneOf(clause, "SELECT", "WHERE", "SET", "BY", "HAVING", "RETURNING", "VALUES", "WITH", "WINDOW", "TO"))
                {
                    return false;
                }

                if (_cursor.IsOneOf(clause, "FROM", "USING"))
                {
                    return IsRelationExpected(clause + 1);
                }
            }

            return IsAfterInherits(level.Start - 1);
        }

        return _cursor.Is(before, "FROM") ? !_cursor.Is(before - 1, "DISTINCT") && !_cursor.IsOneOf(level.Start - 2, "EXTRACT", "SUBSTRING", "TRIM", "OVERLAY") && !_cursor.Is(_cursor.First, "REVOKE")
            : _cursor.IsOneOf(before, "JOIN", "REFERENCES") ? !_cursor.IsOneOf(_cursor.First, "GRANT", "REVOKE")
            : _cursor.Is(before, "INTO") ? !_cursor.IsProcedural || _cursor.IsOneOf(before - 1, "INSERT", "MERGE")
            : _cursor.Is(before, "UPDATE") ? before == level.Start || _cursor.IsSymbol(before - 1, ")")
            : _cursor.Is(before, "USING") ? _cursor.IsOneOf(_cursor.First, "DELETE", "MERGE")
            : _cursor.Is(before, "TABLE") ? _cursor.Is(_cursor.First, "ALTER") && before == _cursor.First + 1
            : _cursor.Is(before, "ON") ? _cursor.Is(_cursor.First, "CREATE") && !_cursor.Is(before - 1, "CONFLICT") && level.Parent is null && Array.Exists(["INDEX", "TRIGGER", "POLICY", "RULE"], word => _cursor.Is(_cursor.First + 1, word) || _cursor.Is(_cursor.First + 2, word))
            : _cursor.Is(before, "LIKE") ? IsTableDefinition && level.Parent is { Parent: null } && _cursor.IsSymbol(before - 1, "(")
            : _cursor.IsSymbol(before, "(") && IsAfterInherits(before);
    }

    /// <summary>Whether the statement creates a table with a list of columns.</summary>
    public bool IsTableDefinition => _cursor.Is(_cursor.First, "CREATE") && Enumerable.Range(_cursor.First + 1, 3).Any(index => _cursor.Is(index, "TABLE") || _cursor.Is(index, "TYPE"));

    /// <summary>The columns that the statement gives to the table that it creates.</summary>
    public ImmutableArray<ScopeColumn> OwnColumns()
    {
        if (!IsTableDefinition || _levels.Values.FirstOrDefault(level => level.Parent is { Parent: null }) is not { } list)
        {
            return [];
        }

        return [.. Items(list).Where(item => item.Start != _cursor.Index && _cursor.NameAt(item.Start) is not null && item.End > item.Start + 1
            && !_cursor.IsOneOf(item.Start, "CONSTRAINT", "PRIMARY", "UNIQUE", "CHECK", "FOREIGN", "EXCLUDE", "LIKE")).Select(item => new ScopeColumn(_cursor.NameAt(item.Start)!))];
    }

    /// <summary>What commas separate between two parentheses, or in a part of them.</summary>
    public IEnumerable<(int Start, int End)> Items(ScopeLevel level, int? from = null, int? to = null)
    {
        var start = from ?? level.Start;
        var end = to ?? level.End;
        for (var index = start; index < end; index++)
        {
            if (_cursor.IsSymbol(index, ",") && _levels.GetValueOrDefault(index) == level)
            {
                yield return (start, index);
                start = index + 1;
            }
        }

        if (start < end)
        {
            yield return (start, end);
        }
    }

    /// <summary>What is after an opening parenthesis.</summary>
    public ScopeLevel? LevelAfter(int opening) => _levels.GetValueOrDefault(opening + 1) is { } level && level.Start == opening + 1 ? level : _here.Start == opening + 1 ? _here : null;

    private bool NameStart(int index) => _cursor.NameAt(index) is not null && !_cursor.IsSymbol(index - 1, ".");

    private bool IsAfterInherits(int opening) => _cursor.IsSymbol(opening, "(") && _cursor.Is(opening - 1, "INHERITS");

    private void FindWithQueries()
    {
        for (var index = _cursor.First; index < _cursor.End; index++)
        {
            if (!_cursor.Is(index, "AS") || _cursor.NameAt(index - 1) is null && !_cursor.IsSymbol(index - 1, ")"))
            {
                continue;
            }

            var opening = _cursor.Is(index + 1, "MATERIALIZED") ? index + 2 : _cursor.Is(index + 1, "NOT") ? index + 3 : index + 1;
            if (!_cursor.IsSymbol(opening, "(") || LevelAfter(opening) is not { } query)
            {
                continue;
            }

            var name = index - 1;
            ImmutableArray<string> columns = [];
            if (_cursor.IsSymbol(name, ")") && _levels.Values.FirstOrDefault(level => level.End == name) is { } list)
            {
                columns = [.. Items(list).Select(item => _cursor.NameAt(item.Start)).OfType<string>()];
                name = list.Start - 2;
            }

            if (_cursor.NameAt(name) is { } known && (_cursor.IsOneOf(name - 1, "WITH", "RECURSIVE") || _cursor.IsSymbol(name - 1, ",")))
            {
                _withQueries.TryAdd(known, (query, columns));
            }
        }
    }

    private void AddRelation(int index)
    {
        var (name, next) = _cursor.NameFrom(index);
        if (index < _cursor.Index && next >= _cursor.Index && _cursor.IsSymbol(_cursor.Index - 1, "."))
        {
            // The user is still writing it.
            return;
        }

        // A function that gives rows can have an alias too.
        var after = _cursor.IsSymbol(next, "(") && _cursor.IsOneOf(index - 1, "FROM", "JOIN", "LATERAL") && LevelAfter(next) is { } arguments ? arguments.End + 1 : next;
        var isNamed = after < _cursor.End && _cursor.Is(after, "AS");
        var alias = isNamed ? after + 1 : after;
        var level = _levels[index];
        var isReferenced = _cursor.IsOneOf(index - 1, "REFERENCES", "LIKE");
        _relations.Add(new(isReferenced ? null : alias < _cursor.End && alias != _cursor.Index && (isNamed ? _cursor.NameAt(alias) is not null : _cursor.IsPlainName(alias) && !_cursor.IsOneOf(alias, "SET", "ENABLE", "DISABLE")) ? _cursor.NameAt(alias)! : name[^1],
            name, index, next, level, level.PartOf(index), null));
    }

    private void AddQuery(int opening)
    {
        if (LevelAfter(opening) is not { } query || !_cursor.IsOneOf(query.Start, "SELECT", "WITH", "VALUES"))
        {
            return;
        }

        var alias = _cursor.Is(query.End + 1, "AS") ? query.End + 2 : query.End + 1;
        var level = _levels[opening];
        if (alias < _cursor.End && alias != _cursor.Index && _cursor.IsPlainName(alias))
        {
            _relations.Add(new(_cursor.NameAt(alias), [], opening, opening, level, level.PartOf(opening), query));
        }
    }

    private ImmutableArray<ScopeColumn> ColumnsOf(ScopeRelation relation, int depth) =>
        depth > 8 ? [] // A recursive query reads itself.
        : relation.Query is { } query ? OutputsOf(query, depth)
        : relation.Name is [var name] && _withQueries.TryGetValue(name, out var with)
            ? with.Columns.IsEmpty ? OutputsOf(with.Query, depth) : [.. with.Columns.Select(column => new ScopeColumn(column))]
        : _columnsOf(relation.Name) ?? [];

    /// <summary>The columns that a query gives, as far as its words say it.</summary>
    private ImmutableArray<ScopeColumn> OutputsOf(ScopeLevel query, int depth)
    {
        var select = Enumerable.Range(query.Start, Math.Max(query.End - query.Start, 0)).FirstOrDefault(index => _levels.GetValueOrDefault(index) == query && _cursor.Is(index, "SELECT"), -1);
        if (select < 0)
        {
            return [];
        }

        var end = Enumerable.Range(select, query.End - select).FirstOrDefault(index => _levels.GetValueOrDefault(index) == query && (_cursor.IsOneOf(index, "FROM", "WHERE", "GROUP", "ORDER", "LIMIT") || query.Cuts.Contains(index)), query.End);
        var from = _cursor.IsOneOf(select + 1, "ALL", "DISTINCT") ? select + 2 : select + 1;
        var columns = ImmutableArray.CreateBuilder<ScopeColumn>();
        foreach (var (first, last) in Items(query, from, end))
        {
            if (_cursor.IsSymbol(last - 1, "*"))
            {
                var alias = _cursor.IsSymbol(last - 2, ".") ? _cursor.NameAt(last - 3) : null;
                columns.AddRange(_relations.Where(relation => relation.Level == query && relation.Part == query.PartOf(select) && (alias is null || relation.Alias == alias)).SelectMany(relation => ColumnsOf(relation, depth + 1)));
            }
            else if (last > first && _cursor.NameAt(last - 1) is { } name)
            {
                columns.Add(new(name));
            }
        }

        return columns.ToImmutable();
    }
}
