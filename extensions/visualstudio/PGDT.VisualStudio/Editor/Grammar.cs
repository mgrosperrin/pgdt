using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PGDT.VisualStudio.Editor;

/// <summary>
/// Reads the TextMate grammar of the VS Code extension, so that both editors have the same colors. The TextMate support of
/// Visual Studio selects a grammar by the extension of a file: it would color the .sql files of every other project too.
/// </summary>
/// <remarks>It knows what our grammar uses, and refuses the rest when it is read.</remarks>
internal sealed class Grammar
{
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "$schema", "comment", "name", "scopeName", "repository", "patterns", "include", "match", "begin", "beginCaptures", "end", "endCaptures", "contentName",
    };

    private static readonly Lazy<Grammar> Shared = new(() =>
    {
        using var json = typeof(Grammar).Assembly.GetManifestResourceStream("pgdt-sql.tmLanguage.json");
        using var document = JsonDocument.Parse(json!);
        return new(document.RootElement.Clone());
    });

    private readonly Dictionary<string, JsonElement> _repository;
    // Two scripts can need the same part of the grammar at the same time.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Rule[]> _included = new(StringComparer.Ordinal);

    private Grammar(JsonElement root)
    {
        _repository = root.GetProperty("repository").EnumerateObject().ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal);
        Start = new(null, new Rule { Patterns = new(() => Read(root.GetProperty("patterns"))) }, null);
    }

    /// <summary>The grammar of scripts.</summary>
    public static Grammar Sql => Shared.Value;

    /// <summary>The state at the start of a text.</summary>
    public State Start { get; }

    /// <summary>Finds the parts of a line that have a scope.</summary>
    /// <param name="line">The line, without its end.</param>
    /// <param name="state">The state at the end of the line before.</param>
    /// <param name="found">Gets each part: where it starts, its length and its scope.</param>
    /// <returns>The state at the end of the line.</returns>
    public static State Tokenize(string line, State state, Action<int, int, string>? found)
    {
        // A pattern that was looked for from an earlier place gives the same answer until the text goes past it.
        var matches = new Dictionary<Regex, Match>();
        var position = 0;
        while (true)
        {
            var (match, rule) = (state.End is { } end ? Find(end) : null, (Rule?)null);
            foreach (var pattern in state.Rule.Patterns.Value)
            {
                // The first one wins at the same place, and the end of the block before all.
                if (Find(pattern.Start!) is { Success: true, Length: > 0 } candidate && (match is not { Success: true } || candidate.Index < match.Index))
                {
                    (match, rule) = (candidate, pattern);
                }
            }

            if (match is not { Success: true })
            {
                Add(position, line.Length, state.ContentScope);
                return state;
            }

            Add(position, match.Index, state.ContentScope);
            if (rule is null)
            {
                AddMatch(match, state.Rule.Name, state.Rule.EndCaptures);
                state = state.Parent!;
            }
            else
            {
                AddMatch(match, rule.Name, rule.StartCaptures);
                if (rule.End is not null)
                {
                    state = new(state, rule, rule.EndOf(match));
                }
            }

            position = match.Index + match.Length;
        }

        Match Find(Regex pattern)
        {
            if (!matches.TryGetValue(pattern, out var known) || (known.Success && known.Index < position))
            {
                matches[pattern] = known = pattern.Match(line, position);
            }

            return known;
        }

        void AddMatch(Match match, string? scope, Dictionary<int, string>? captures)
        {
            if (captures is null)
            {
                Add(match.Index, match.Index + match.Length, scope);
                return;
            }

            foreach (var capture in captures)
            {
                var group = match.Groups[capture.Key];
                Add(group.Index, group.Index + group.Length, capture.Value);
            }
        }

        void Add(int start, int end, string? scope)
        {
            if (scope is not null && end > start)
            {
                found?.Invoke(start, end - start, scope);
            }
        }
    }

    private Rule[] Read(JsonElement patterns) => patterns.EnumerateArray().SelectMany(pattern =>
        pattern.TryGetProperty("include", out var include) ? Include(include.GetString()!.TrimStart('#')) : [ReadRule(pattern)]).ToArray();

    private Rule[] Include(string name)
    {
        if (!_included.TryGetValue(name, out var rules))
        {
            var item = _repository[name];
            _included[name] = rules = item.TryGetProperty("match", out _) || item.TryGetProperty("begin", out _) ? [ReadRule(item)] : Read(item.GetProperty("patterns"));
        }

        return rules;
    }

    private Rule ReadRule(JsonElement item)
    {
        if (item.EnumerateObject().Select(property => property.Name).FirstOrDefault(name => !Known.Contains(name)) is { } unknown)
        {
            throw new NotSupportedException("The grammar uses " + unknown);
        }

        var scope = Text("name");
        return new()
        {
            Name = scope,
            ContentName = Text("contentName") ?? scope,
            Start = new(Text("match") ?? Text("begin")!, RegexOptions.CultureInvariant),
            End = Text("end"),
            StartCaptures = Captures("beginCaptures"),
            EndCaptures = Captures("endCaptures"),
            // Read when a block starts: a rule can include itself.
            Patterns = new(() => item.TryGetProperty("patterns", out var patterns) ? Read(patterns) : []),
        };

        string? Text(string property) => item.TryGetProperty(property, out var value) ? value.GetString() : null;

        Dictionary<int, string>? Captures(string property) => item.TryGetProperty(property, out var value)
            ? value.EnumerateObject().ToDictionary(capture => int.Parse(capture.Name, CultureInfo.InvariantCulture), capture => capture.Value.GetProperty("name").GetString()!) : null;
    }

    /// <summary>The blocks that are open at a place, such as a comment or the body of a function.</summary>
    internal sealed class State(State? parent, Rule rule, Regex? end) : IEquatable<State>
    {
        public State? Parent { get; } = parent;

        public Rule Rule { get; } = rule;

        public Regex? End { get; } = end;

        public string? ContentScope => Rule.ContentName;

        public bool Equals(State? other)
        {
            var (one, two) = (this, other);
            while (!ReferenceEquals(one, two))
            {
                if (one is null || two is null || !ReferenceEquals(one.Rule, two.Rule) || !ReferenceEquals(one.End, two.End))
                {
                    return false;
                }

                (one, two) = (one.Parent, two.Parent);
            }

            return true;
        }

        public override bool Equals(object? obj) => Equals(obj as State);

        public override int GetHashCode() => End?.GetHashCode() ?? 0;
    }

    internal sealed class Rule
    {
        private readonly ConcurrentDictionary<string, Regex> _ends = new(StringComparer.Ordinal);

        public string? Name { get; init; }

        public string? ContentName { get; init; }

        public Regex? Start { get; init; }

        public string? End { get; init; }

        /// <summary>What ends the block that this text started: a <c>\1</c> is a part of that text, such as the tag of a body.</summary>
        public Regex EndOf(Match start) => _ends.GetOrAdd(
            Regex.Replace(End!, @"\\(\d)", number => Regex.Escape(start.Groups[int.Parse(number.Groups[1].Value, CultureInfo.InvariantCulture)].Value)),
            pattern => new(pattern, RegexOptions.CultureInvariant));

        public Dictionary<int, string>? StartCaptures { get; init; }

        public Dictionary<int, string>? EndCaptures { get; init; }

        public Lazy<Rule[]> Patterns { get; init; } = new(() => []);
    }
}
