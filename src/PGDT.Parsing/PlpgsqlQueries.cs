using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.RegularExpressions;
using PGDT.Text;

namespace PGDT.Parsing;

/// <summary>What the statements of a PL/pgSQL body give to the SQL that they contain, without any catalog.</summary>
/// <remarks>
/// The tree does not say in which block a variable is. Here, a variable is known in the whole body, and two variables with the
/// same name are one: this never makes a valid body look wrong.
/// </remarks>
public sealed partial class PlpgsqlQueries
{
    private const string Prefix = "SELECT ";

    // What a function tries, knowing that it can be missing.
    private static readonly FrozenSet<string> Tolerant = FrozenSet.Create(
        StringComparer.Ordinal, "undefined_table", "undefined_column", "undefined_function", "undefined_object", "undefined_parameter", "invalid_schema_name", "ambiguous_column",
        "datatype_mismatch", "syntax_error_or_access_rule_violation", "42P01", "42703", "42883", "42704", "42P02", "3F000", "42702", "42804", "42000");

    private readonly string _body;
    private readonly PlpgsqlParseResult _result;
    private readonly List<EmbeddedQuery> _queries = [];
    private readonly Dictionary<string, string?> _variables = new(StringComparer.Ordinal);
    private readonly HashSet<string> _outerVariables = new(StringComparer.Ordinal);
    private readonly HashSet<string> _labels = new(StringComparer.Ordinal);
    private readonly HashSet<string> _opaque = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<EmbeddedQuery?>> _sources = new(StringComparer.Ordinal);
    private readonly List<(int Start, int End)> _claimed = [];
    private readonly List<int> _lines = [0];
    private readonly Dictionary<int, EmbeddedQuery?> _cursors = [];
    private ImmutableArray<(string Kind, JsonElement Value)> _datums = [];
    private ImmutableHashSet<string> _hidden = [];

    private PlpgsqlQueries(PlpgsqlParseResult result)
    {
        _result = result;
        _body = result.Content;
        for (var index = _body.IndexOf('\n', StringComparison.Ordinal); index >= 0; index = _body.IndexOf('\n', index + 1))
        {
            _lines.Add(index + 1);
        }
    }

    /// <summary>The SQL of the body: statements, conditions, values.</summary>
    public IReadOnlyList<EmbeddedQuery> Queries => _queries;

    /// <summary>
    /// The variables, with their type as written: those that are declared, those of loops, and those that PL/pgSQL gives, such as
    /// <c>found</c>. The type is <see langword="null"/> when two variables have the name, or when the body does not say it. The
    /// parameters of the function are not there.
    /// </summary>
    public IReadOnlyDictionary<string, string?> Variables => _variables;

    /// <summary>The other names of parameters or variables, with what they stand for, such as <c>$1</c>.</summary>
    public ImmutableArray<(string Name, string Target)> Aliases { get; private set; } = [];

    /// <summary>The variables of the first block, which the whole body sees.</summary>
    public IReadOnlySet<string> OuterVariables => _outerVariables;

    /// <summary>Whether the body says what a name means when it is both a variable and a column.</summary>
    public bool ChoosesNames { get; private set; }

    /// <summary>The names that can come before the one of a variable.</summary>
    public IReadOnlySet<string> Labels => _labels;

    /// <summary>
    /// For the variables that take the columns of what they get, the queries that give it. Nothing for a variable that also gets
    /// something else, such as the result of <c>EXECUTE</c>.
    /// </summary>
    /// <param name="variable">The name of the variable.</param>
    public ImmutableArray<EmbeddedQuery> SourcesOf(string variable) =>
        !_opaque.Contains(variable) && _sources.TryGetValue(variable, out var sources) && sources.TrueForAll(source => source is not null) ? [.. sources.OfType<EmbeddedQuery>()] : [];

    /// <summary>Whether something else than a query can give its columns to a variable.</summary>
    /// <param name="variable">The name of the variable.</param>
    public bool IsOpaque(string variable) => _opaque.Contains(variable) || (_sources.TryGetValue(variable, out var sources) && sources.Contains(null));

    /// <summary>The columns of variables that get a value with <c>INTO</c> or with <c>:=</c>, and a place where the body has each of them.</summary>
    /// <remarks>Nothing when the body handles the error of a column that does not exist: the tree does not say which one.</remarks>
    public ImmutableArray<(string Variable, string Column, TextSpan Span)> WrittenColumns { get; private set; } = [];

    /// <summary>Reads a body, or gives <see langword="null"/> when the parser could not.</summary>
    /// <param name="result">The body.</param>
    public static PlpgsqlQueries? Read(PlpgsqlParseResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Function is not { } function)
        {
            return null;
        }

        var queries = new PlpgsqlQueries(result);
        queries.Read(function.Root.Json);
        return queries;
    }

    private void Read(JsonElement function)
    {
        _datums = function.TryGetProperty("datums", out var datums) ? [.. datums.EnumerateArray().Select(KindOf)] : [];
        foreach (var (kind, datum) in _datums.Where(datum => datum.Kind is "PLpgSQL_var" or "PLpgSQL_rec"))
        {
            if (datum.TryGetProperty("lineno", out _) || Text(datum, "refname") is "found" or "new" or "old")
            {
                var name = Text(datum, "refname")!;
                Add(name, kind == "PLpgSQL_rec" ? "record" : TypeOf(datum));
            }
        }

        foreach (var variables in _result.Variables.GroupBy(variable => variable.Name, StringComparer.Ordinal))
        {
            // The tree has temporary names for some types.
            var types = variables.Select(variable => variable.TypeName).Distinct(StringComparer.Ordinal).ToList();
            var isUsedTwice = _datums.Count(datum => datum.Kind is "PLpgSQL_var" or "PLpgSQL_rec" && Text(datum.Value, "refname") == variables.Key) > variables.Count();
            _variables[variables.Key] = types is [var only] && !isUsedTwice ? only : null;
        }

        ReadOuterVariables();
        ReadAliases();
        ReadWrittenColumns();
        for (var index = 0; index < _datums.Length; index++)
        {
            if (_datums[index].Value is { ValueKind: JsonValueKind.Object } datum)
            {
                // A declaration sees those before it.
                _hidden = [.. _outerVariables.Where(name => !_datums.Take(index).Any(other => Text(other.Value, "refname") == name))];
                var line = LineOf(datum, 1);
                if (datum.TryGetProperty("default_val", out var value))
                {
                    Visit(value, line, isTolerated: false);
                }

                if (datum.TryGetProperty("cursor_explicit_expr", out var cursor))
                {
                    _cursors[index] = ReadQuery(KindOf(cursor).Value, line, isTolerated: false);
                }
            }
        }

        _hidden = [];
        if (function.TryGetProperty("action", out var action))
        {
            Visit(action, 1, isTolerated: false);
        }
    }

    private void Add(string name, string? type) => _variables[name] = _variables.TryGetValue(name, out var other) && other != type ? null : type;

    private void ReadOuterVariables()
    {
        var tokens = _result.Tokens;
        var start = Enumerable.Range(0, tokens.Count).FirstOrDefault(index => tokens.IsWord(index, "begin"), tokens.Count);
        var end = start == tokens.Count ? _body.Length : tokens[start].Span.Start;
        ChoosesNames = VariableConflict().IsMatch(_body[..end]);
        for (var index = 0; index < start; index++)
        {
            if (QualifiedName.IsNamePart(tokens[index].Kind) && NameOf(tokens, index) is var name && _variables.ContainsKey(name)
                && (index == 0 || tokens.IsWord(Previous(index), "declare") || tokens.IsSymbol(Previous(index), ";")))
            {
                _outerVariables.Add(name);
            }
        }

        int Previous(int index)
        {
            do
            {
                index--;
            }
            while (index > 0 && tokens[index].Kind == SqlTokenKind.Comment);

            return index;
        }
    }

    [GeneratedRegex(@"#\s*variable_conflict\s+use_", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VariableConflict();

    private void ReadAliases()
    {
        var tokens = _result.Tokens;
        var aliases = ImmutableArray.CreateBuilder<(string, string)>();
        for (var index = 0; index < tokens.Count; index++)
        {
            var (word, target) = (QualifiedName.NextSignificant(tokens, index), 0);
            if (QualifiedName.IsNamePart(tokens[index].Kind) && tokens.IsWord(word, "alias") && tokens.IsWord(target = QualifiedName.NextSignificant(tokens, word), "for"))
            {
                target = QualifiedName.NextSignificant(tokens, target);
                if (target < tokens.Count)
                {
                    aliases.Add((NameOf(tokens, index), NameOf(tokens, target)));
                }
            }
        }

        Aliases = aliases.ToImmutable();
    }

    private void ReadWrittenColumns()
    {
        if (_datums.Where(datum => datum.Kind == "PLpgSQL_recfield").Select(datum => datum.Value).ToList() is not { Count: > 0 } fields || IsTolerant(_result.Function!.Root.Json))
        {
            return;
        }

        var tokens = _result.Tokens;
        var found = ImmutableArray.CreateBuilder<(string, string, TextSpan)>();
        foreach (var field in fields)
        {
            if (Text(field, "fieldname") is not { } column || Text(DatumOf(field, "recparentno").Value, "refname") is not { } variable)
            {
                continue;
            }

            for (var index = 0; index + 2 < tokens.Count; index++)
            {
                if (tokens.IsSymbol(index + 1, ".") && QualifiedName.IsNamePart(tokens[index].Kind) && QualifiedName.IsNamePart(tokens[index + 2].Kind)
                    && NameOf(tokens, index) == variable && NameOf(tokens, index + 2) == column)
                {
                    found.Add((variable, column, TextSpan.FromBounds(tokens[index].Span.Start, tokens[index + 2].Span.End)));
                    break;
                }
            }
        }

        WrittenColumns = found.ToImmutable();
    }

    private static string NameOf(TokenList tokens, int index) => QualifiedName.IsNamePart(tokens[index].Kind) ? PlpgsqlReader.NameOf(tokens, index) : tokens.TextOf(index).ToString();

    private void Visit(JsonElement node, int line, bool isTolerated)
    {
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in node.EnumerateArray())
            {
                Visit(item, line, isTolerated);
            }

            return;
        }

        if (node.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var (kind, value) in node.EnumerateObject().Select(property => (property.Name, property.Value)))
        {
            if (!kind.StartsWith("PLpgSQL_", StringComparison.Ordinal))
            {
                Visit(value, line, isTolerated);
            }
            else if (kind == "PLpgSQL_expr")
            {
                ReadQuery(value, line, isTolerated);
            }
            else if (kind is not ("PLpgSQL_var" or "PLpgSQL_rec" or "PLpgSQL_row" or "PLpgSQL_recfield"))
            {
                VisitStatement(kind, value, LineOf(value, line), isTolerated);
            }
        }
    }

    private void VisitStatement(string kind, JsonElement statement, int line, bool isTolerated)
    {
        if (Text(statement, "label") is { } label)
        {
            _labels.Add(label);
        }

        // The parts that need nothing special.
        var others = statement.EnumerateObject().ToList();
        switch (kind)
        {
            case "PLpgSQL_stmt_block" when statement.TryGetProperty("exceptions", out var handlers):
                var body = others.Find(part => part.Name == "body");
                Visit(body.Value, line, isTolerated || IsTolerant(handlers));
                others.Remove(body);
                break;
            case "PLpgSQL_stmt_execsql" or "PLpgSQL_stmt_fors":
                var query = others.Find(part => part.Name is "sqlstmt" or "query");
                var source = ReadQuery(KindOf(query.Value).Value, line, isTolerated);
                AddSource(statement, kind == "PLpgSQL_stmt_fors" ? "var" : "target", source);
                others.Remove(query);
                break;
            case "PLpgSQL_stmt_forc" or "PLpgSQL_stmt_fetch":
                AddSource(statement, kind == "PLpgSQL_stmt_forc" ? "var" : "target", _cursors.GetValueOrDefault(NumberOf(statement, "curvar")));
                break;
            case "PLpgSQL_stmt_dynfors" or "PLpgSQL_stmt_dynexecute":
                AddSource(statement, kind == "PLpgSQL_stmt_dynfors" ? "var" : "target", source: null);
                break;
            case "PLpgSQL_stmt_assign" or "PLpgSQL_stmt_foreach_a" when DatumOf(statement, "varno") is ("PLpgSQL_rec", var record):
                _opaque.Add(Text(record, "refname")!);
                break;
            case "PLpgSQL_stmt_call":
                // OUT arguments.
                var text = Text(KindOf(statement.GetProperty("expr")).Value, "query") ?? "";
                _opaque.UnionWith(_variables.Keys.Where(name => text.Contains(name, StringComparison.OrdinalIgnoreCase)));
                break;
            default:
                break;
        }

        foreach (var part in others)
        {
            Visit(part.Value, line, isTolerated);
        }
    }

    private void AddSource(JsonElement statement, string property, EmbeddedQuery? source)
    {
        if (statement.TryGetProperty(property, out var target) && KindOf(target) is ("PLpgSQL_rec", var record) && Text(record, "refname") is { } name)
        {
            if (!_sources.TryGetValue(name, out var sources))
            {
                _sources.Add(name, sources = []);
            }

            sources.Add(source);
        }
    }

    private static bool IsTolerant(JsonElement handlers) =>
        handlers.GetRawText() is var text && Tolerant.Any(name => text.Contains($"\"{name}\"", StringComparison.Ordinal));

    private EmbeddedQuery? ReadQuery(JsonElement expression, int line, bool isTolerated)
    {
        if (Text(expression, "query") is not { } text)
        {
            return null;
        }

        var mode = expression.TryGetProperty("parseMode", out var number) ? number.GetInt32() : 0;
        var start = 0;
        var end = text.Length;
        string? target = null;
        if (mode >= 3)
        {
            // variable := value
            var tokens = SqlScanner.Scan(SourceText.From(text));
            var depth = 0;
            for (var index = 0; index < tokens.Count && start == 0; index++)
            {
                depth += tokens.IsSymbol(index, "[") ? 1 : tokens.IsSymbol(index, "]") ? -1 : 0;
                if (depth == 0 && (tokens.IsSymbol(index, ":=") || tokens.IsSymbol(index, "=")))
                {
                    (target, start) = (text[..tokens[index].Span.Start].TrimEnd(), tokens[index].Span.End);
                }
            }
        }
        else if (text.StartsWith("\"__Case__Variable_", StringComparison.Ordinal))
        {
            // CASE value WHEN 1, 2: the parser writes "variable" IN (1, 2).
            (start, end) = (text.IndexOf('(', StringComparison.Ordinal) + 1, text.LastIndexOf(')'));
        }

        var prefix = mode == 0 ? "" : Prefix;
        var script = PostgresSqlParser.Instance.ParseScript(SourceText.From(prefix + text[start..end]));
        if (script.Errors.Count > 0 || script.Statements is not [var statement])
        {
            return null;
        }

        var query = new EmbeddedQuery(statement, Locate(text, start, end, line), start - prefix.Length, target, isTolerated) { HiddenVariables = _hidden };
        _queries.Add(query);
        return query;
    }

    /// <summary>Where a text of the tree is in the body. The tree only has the line of the statement.</summary>
    private int? Locate(string text, int start, int end, int line)
    {
        // PERFORM becomes SELECT.
        var written = text[start..end];
        return Find(written, 0) ?? (written.StartsWith("SELECT", StringComparison.Ordinal) ? Find(written[6..], 6) : null);

        int? Find(string part, int skipped)
        {
            var first = part.Length - part.AsSpan().TrimStart().Length;
            part = part.Trim();
            for (var index = _lines[Math.Min(line, _lines.Count) - 1]; part.Length > 0 && index + part.Length <= _body.Length; index++)
            {
                if (Matches(part, index) && IsWhole(index, index + part.Length) && !_claimed.Exists(claimed => claimed.Start < index + part.Length && index < claimed.End))
                {
                    _claimed.Add((index, index + part.Length));
                    return index - first - skipped - start;
                }
            }

            return null;
        }

        bool Matches(string part, int at)
        {
            for (var index = 0; index < part.Length; index++)
            {
                // The parser puts spaces in the place of INTO.
                if (part[index] != _body[at + index] && part[index] != ' ')
                {
                    return false;
                }
            }

            return true;
        }

        bool IsWhole(int from, int to) => (from == 0 || !IsPart(_body[from - 1]) || !IsPart(_body[from])) && (to == _body.Length || !IsPart(_body[to]) || !IsPart(_body[to - 1]));

        static bool IsPart(char character) => char.IsLetterOrDigit(character) || character is '_' or '$' or '.' or '"';
    }

    /// <summary>The variable whose number a property has.</summary>
    private (string Kind, JsonElement Value) DatumOf(JsonElement node, string name) => NumberOf(node, name) is var number && number < _datums.Length ? _datums[number] : default;

    /// <summary>The tree leaves out a number that is 0.</summary>
    private static int NumberOf(JsonElement node, string name) => node.TryGetProperty(name, out var number) ? number.GetInt32() : 0;

    private static int LineOf(JsonElement node, int line) => node.ValueKind == JsonValueKind.Object && node.TryGetProperty("lineno", out var number) ? number.GetInt32() : line;

    private static string? Text(JsonElement node, string name) => node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var text) ? text.GetString() : null;

    private static string? TypeOf(JsonElement variable) =>
        variable.TryGetProperty("datatype", out var type) && Text(KindOf(type).Value, "typname") is { } name && !name.StartsWith("pgdt_type_", StringComparison.Ordinal) ? name : null;

    /// <summary>Each node is an object with one member, whose name is the kind.</summary>
    private static (string Kind, JsonElement Value) KindOf(JsonElement node) =>
        node.ValueKind == JsonValueKind.Object ? node.EnumerateObject().Select(member => (member.Name, member.Value)).DefaultIfEmpty(("", default)).First() : ("", default);
}

/// <summary>A query or an expression in a PL/pgSQL body.</summary>
public sealed class EmbeddedQuery
{
    private readonly int? _start;
    private readonly int _shift;

    internal EmbeddedQuery(ParsedStatement statement, int? start, int shift, string? target, bool isTolerated)
    {
        Statement = statement;
        Target = target;
        IsTolerated = isTolerated;
        _start = start;
        _shift = shift;
    }

    /// <summary>The query. An expression is a <c>SELECT</c> with one column.</summary>
    public ParsedStatement Statement { get; }

    /// <summary>What gets the value, as written before <c>:=</c>.</summary>
    public string? Target { get; }

    /// <summary>For a value in the first <c>DECLARE</c>, the variables of this block that only come after it.</summary>
    public ImmutableHashSet<string> HiddenVariables { get; init; } = [];

    /// <summary>Whether the body handles the error of a name that does not exist.</summary>
    public bool IsTolerated { get; }

    /// <summary>Where <see cref="Target"/> is in the body, if known.</summary>
    public TextSpan? TargetSpan => _start is { } start && Target is { } target && start >= 0 ? new(start, target.Length) : null;

    /// <summary>Converts a span of <see cref="Statement"/> to one of the body, if the place is known.</summary>
    /// <param name="span">The span.</param>
    public TextSpan? ToBody(TextSpan span) => _start is { } start && start + _shift + span.Start >= 0 ? new(start + _shift + span.Start, span.Length) : null;
}
