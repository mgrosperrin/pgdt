using System.Collections.Immutable;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.LanguageServer;

/// <summary>A name in a script, and what it is.</summary>
/// <param name="Span">The name alone, without what is before the last dot.</param>
/// <param name="Id">The element.</param>
/// <param name="IsDefinition">Whether the element is defined here.</param>
internal sealed record Occurrence(TextSpan Span, ElementId Id, bool IsDefinition);

/// <summary>
/// What the names of a file mean. The compiler says which elements a statement defines and uses, and one place for each;
/// here each token that has the name of one of them finds its element. Computed when someone asks.
/// </summary>
internal sealed class FileSymbols
{
    // The compiler applies these to an element, which does not depend on them.
    private static readonly string[] Changes = ["COMMENT", "ALTER", "GRANT", "REVOKE", "SECURITY"];

    private readonly ProjectSnapshot _project;
    private readonly Lazy<ImmutableArray<Occurrence>> _occurrences;

    public FileSymbols(SourceText text, ProjectSnapshot project, ImmutableArray<Element> elements, ImmutableArray<Dependency> uses)
    {
        _project = project;
        Text = text;
        Tokens = PostgresSqlParser.Instance.Scan(text);
        Statements = [.. StatementSplitter.Split(Tokens)];
        Elements = elements;
        _occurrences = new(() => [.. Statements.SelectMany(statement => Find(statement, [.. elements.Where(element => statement.Contains(element.Origin!.Span.Start))], [.. uses.Where(use => statement.Contains(use.Location!.Span.Start))]))
            .DistinctBy(occurrence => occurrence.Span).OrderBy(occurrence => occurrence.Span)]);
    }

    public SourceText Text { get; }

    public TokenList Tokens { get; }

    /// <summary>The statements, even those that PostgreSQL would refuse.</summary>
    public ImmutableArray<TextSpan> Statements { get; }

    /// <summary>What the file defines.</summary>
    public ImmutableArray<Element> Elements { get; }

    /// <summary>All the names whose element is known, in the order of the text.</summary>
    public ImmutableArray<Occurrence> Occurrences => _occurrences.Value;

    /// <summary>The name at a place, or just before it.</summary>
    public Occurrence? At(int offset) => Occurrences.FirstOrDefault(occurrence => occurrence.Span.Contains(offset)) ?? Occurrences.FirstOrDefault(occurrence => occurrence.Span.End == offset);

    /// <summary>The statement that defines an element, or its name when nothing is around it.</summary>
    public TextSpan StatementOf(Element element) => Statements.FirstOrDefault(statement => statement.Contains(element.Origin!.Span.Start), element.Origin!.Span);

    private IEnumerable<Occurrence> Find(TextSpan statement, ImmutableArray<Element> elements, ImmutableArray<Dependency> uses)
    {
        var first = Math.Max(Tokens.IndexAt(statement.Start), 0);
        var isChange = Array.Exists(Changes, word => Tokens.IsWord(first, word));
        var known = elements.Select(element => (element.Id, element.Origin!.Span, IsDefinition: true)).Concat(uses.Select(use => (Id: use.DependsOn, use.Location!.Span, IsDefinition: false))).ToArray();
        var byName = known.ToLookup(item => item.Id.Name.Name, StringComparer.Ordinal);
        var schemas = known.Select(item => item.Id.Name).Where(name => name.Parts.Length > 1).Select(name => name.Parts[0]).Distinct(StringComparer.Ordinal)
            .Select(schema => _project.Model.Find(new("schema", new(schema)))?.Id).OfType<ElementId>().ToDictionary(schema => schema.Name.Name, StringComparer.Ordinal);
        var arguments = RoutineNames.Arguments(Tokens, first, Tokens.IndexAt(statement.End)).ToHashSet();
        var argumentNames = arguments.Select(index => NameAt(Tokens, index)!).ToHashSet(StringComparer.Ordinal);
        var routine = RoutineNames.NameOf(Tokens, first);
        var isProcedural = false;
        for (var index = first; index < Tokens.Count && Tokens[index].Span.Start < statement.End; index++)
        {
            isProcedural |= Tokens.IsWord(index, "LANGUAGE") && NameAt(Tokens, index + 1) == "plpgsql";
        }

        for (var index = first; index < Tokens.Count && Tokens[index].Span.Start < statement.End; index++)
        {
            if (Tokens[index].Kind == SqlTokenKind.StringLiteral)
            {
                // The body of a routine is a script in a text.
                if (QuotesOf(index) is > 0 and var quotes)
                {
                    var start = Tokens[index].Span.Start + quotes;
                    var inner = PostgresSqlParser.Instance.Scan(SourceText.From(Text.GetText(new(start, Tokens[index].Span.Length - (2 * quotes)))));
                    var variables = isProcedural ? RoutineNames.Variables(inner).Concat(argumentNames).ToHashSet(StringComparer.Ordinal) : [];
                    foreach (var occurrence in FindIn(inner, 0, inner.Count, start, (list, name) => list.IsSymbol(name - 1, ".")
                        ? NameAt(list, name - 2) == routine && argumentNames.Contains(NameAt(list, name)!) : variables.Contains(NameAt(list, name)!)))
                    {
                        yield return occurrence;
                    }
                }

                continue;
            }

            var last = index;
            while (last < Tokens.Count && Tokens[last].Span.Start < statement.End && Tokens[last].Kind != SqlTokenKind.StringLiteral)
            {
                last++;
            }

            foreach (var occurrence in FindIn(Tokens, index, last, 0, (_, name) => arguments.Contains(name)))
            {
                yield return occurrence;
            }

            index = last - 1;
        }

        // How many characters are on each side of a body, or 0 when a text is not one. With a quote in it, places would move.
        int QuotesOf(int index)
        {
            var text = Tokens.TextOf(index);
            var quotes = text is ['$', ..] ? text[1..].IndexOf('$') + 2
                : text is ['\'', .., '\''] && Tokens.IsWord(index - 1, "AS") && !text[1..^1].Contains('\'') ? 1 : 0;
            return text.Length >= 2 * quotes ? quotes : 0;
        }

        IEnumerable<Occurrence> FindIn(TokenList list, int from, int to, int shift, Func<TokenList, int, bool> isVariable)
        {
            // A query between parentheses can use the same alias for something else.
            var aliases = new Aliases(null);
            var found = new List<(int Index, ElementId Id, bool IsDefinition)>();
            var open = new List<(int Index, QualifiedName? Around, Aliases Aliases)>();

            // In users (id, name), what is between the parentheses belongs to users.
            var around = new Stack<QualifiedName?>();
            for (var index = from; index < to; index++)
            {
                if (list.IsSymbol(index, "("))
                {
                    aliases = new(aliases);
                    around.Push(found is [.., var before] && before.Index == index - 1 ? before.Id.Name : around.FirstOrDefault());
                    continue;
                }

                if (list.IsSymbol(index, ")"))
                {
                    aliases = aliases.Outer ?? aliases;
                    _ = around.TryPop(out _);
                    continue;
                }

                if (NameAt(list, index) is not { } name)
                {
                    continue;
                }

                var span = list[index].Span.Shift(shift);
                var isBeforeDot = list.IsSymbol(index + 1, ".");
                var candidates = byName[name].ToArray();
                if (candidates.Length == 0)
                {
                    if (isBeforeDot && schemas.TryGetValue(name, out var schema))
                    {
                        found.Add((index, schema, false));
                    }
                    else if (isChange && NamedAt(list, index) is { } changed)
                    {
                        found.Add((index, changed, false));
                    }

                    continue;
                }

                // The compiler gives the place of the whole name, with its schema, or the one of the word CONSTRAINT.
                var exact = candidates.Where(item => (item.Span.Contains(span) && item.Span.Length <= span.Length + (item.Id.ToDisplay().Length * 2))
                    || (item.IsDefinition && index > from && item.Span == list[index - 1].Span.Shift(shift))).ToArray();
                if (exact.Length == 0 && isVariable(list, index))
                {
                    continue;
                }

                var ids = (exact.Length > 0 ? exact : candidates).Select(item => item.Id).Distinct().ToArray();
                if (exact.Length > 0 && ids.Length == 1)
                {
                    Add(index, ids[0], exact.Any(item => item.IsDefinition));
                }
                else if (candidates.Select(item => item.Id).Distinct().ToArray() is [var only] && IsPossible(only, list, index))
                {
                    Add(index, only, false);
                }
                else
                {
                    open.Add((index, around.FirstOrDefault(), aliases));
                }
            }

            // Which of several columns: the word before the dot says it.
            foreach (var (index, parent, names) in open)
            {
                // A view defines columns with the names of those that it reads: here they are read.
                var ids = byName[NameAt(list, index)!].OrderBy(item => item.IsDefinition).Select(item => item.Id).Distinct().ToArray();
                var qualifier = list.IsSymbol(index - 1, ".") ? NameAt(list, index - 2) : null;
                var owner = qualifier is null ? null : names.Find(qualifier)?.Name;
                var chosen = qualifier is null
                    ? ids.FirstOrDefault(id => parent is not null && parent.Equals(id.Name.Qualifier)) ?? ids.FirstOrDefault(id => IsPossible(id, list, index))
                    : ids.FirstOrDefault(id => id.Name.Qualifier is { } container && (container.Equals(owner) || (owner is null && container.Name == qualifier)));
                if (chosen is not null)
                {
                    found.Add((index, chosen, false));
                }
            }

            return found.Select(item => new Occurrence(list[item.Index].Span.Shift(shift), item.Id, item.IsDefinition));

            void Add(int index, ElementId id, bool isDefinition)
            {
                found.Add((index, id, isDefinition));
                aliases.Names.TryAdd(id.Name.Name, id);
                var next = list.IsWord(index + 1, "AS") ? index + 2 : index + 1;
                if (next < to && NameAt(list, next) is { } alias && list[next].Kind == SqlTokenKind.Identifier)
                {
                    aliases.Names[alias] = id;
                }
            }
        }

        // The complete name until this token: a schema, what is in it, or a column.
        ElementId? NamedAt(TokenList list, int index)
        {
            var parts = new Stack<string>([NameAt(list, index)!]);
            while (list.IsSymbol(index - 1, ".") && NameAt(list, index - 2) is { } before)
            {
                parts.Push(before);
                index -= 2;
            }

            return _project.Named([.. parts]).FirstOrDefault();
        }

        // A.b is a column of A or something of the schema A: not another thing named b.
        bool IsPossible(ElementId id, TokenList list, int index)
        {
            if (!list.IsSymbol(index - 1, ".") || NameAt(list, index - 2) is not { } qualifier)
            {
                return id.Name.Parts.Length < 3 || !list.IsSymbol(index + 1, "(");
            }

            return id.Name.Qualifier is not { } parent || parent.Parts.Length > 1 || parent.Name == qualifier;
        }
    }

    /// <summary>The names that a query gives to its tables.</summary>
    private sealed class Aliases(Aliases? outer)
    {
        public Aliases? Outer { get; } = outer;

        public Dictionary<string, ElementId> Names { get; } = new(StringComparer.Ordinal);

        public ElementId? Find(string name) => Names.GetValueOrDefault(name) ?? Outer?.Find(name);
    }

    /// <summary>The name that a token writes, or nothing when it is not one.</summary>
    internal static string? NameAt(TokenList tokens, int index)
    {
        if (index < 0 || index >= tokens.Count || tokens[index] is not ({ Kind: SqlTokenKind.Identifier } or { Kind: SqlTokenKind.Keyword, KeywordCategory: not SqlKeywordCategory.Reserved }))
        {
            return null;
        }

        var text = tokens.TextOf(index);
        return text is ['"', .., '"'] && text.Length > 1 ? text[1..^1].ToString().Replace("\"\"", "\"", StringComparison.Ordinal) : text.Contains('"') ? null : IdentifierRules.Fold(text.ToString());
    }
}
