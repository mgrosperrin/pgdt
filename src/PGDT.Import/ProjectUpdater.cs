using System.Collections.Immutable;
using System.Text;
using PGDT.Comparison;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Elements;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.Import;

/// <summary>What happens to a file.</summary>
public enum FileUpdateKind
{
    /// <summary>It is new.</summary>
    Create,

    /// <summary>A part of it changes.</summary>
    Alter,

    /// <summary>Nothing is left in it.</summary>
    Delete,
}

/// <summary>A script that changes.</summary>
/// <param name="Path">From the folder of the project, with <c>/</c>.</param>
/// <param name="Kind">What happens to it.</param>
/// <param name="Text">All that it has now.</param>
public sealed record FileUpdate(string Path, FileUpdateKind Kind, string Text);

/// <summary>What brings a project in line with another structure.</summary>
/// <param name="Files">The files that change, sorted by path. None of them must be written when there are errors.</param>
/// <param name="Project">The project after the changes.</param>
/// <param name="Left">What still differs. Nothing, unless something is wrong.</param>
public sealed record ProjectUpdate(ImmutableArray<FileUpdate> Files, ProjectCompilation Project, ImmutableArray<ReportedDifference> Left);

/// <summary>
/// Writes Differences in the scripts of a project. Only the statements that say something else change: the others, the
/// comments between them and the order of a file stay as people wrote them.
/// </summary>
public sealed class ProjectUpdater
{
    private const int MaximumPasses = 5;

    private readonly ProjectCompilation _project;
    private readonly Func<string, bool> _isTaken;
    private readonly CancellationToken _cancellationToken;
    private readonly Model _before;
    private readonly Model _after;
    private readonly ImmutableArray<ElementId> _wrong;
    private readonly PlanningContext _old;
    private readonly PlanningContext _new;
    private readonly Dictionary<string, ParsedScript> _scripts = [];

    // What each statement of a project is about, and the other way. A unit is an element that has its own statement.
    private readonly Dictionary<ElementId, List<Place>> _definitions = [];
    private readonly Dictionary<ElementId, List<Place>> _supplements = [];
    private readonly Dictionary<Place, HashSet<ElementId>> _users = [];

    // What comes with the statement of another element, such as the sequence of a serial column.
    private readonly Dictionary<ElementId, ElementId> _bringers = [];

    private readonly HashSet<Place> _removed = [];
    private readonly Dictionary<Place, string> _replaced = [];
    private readonly Dictionary<Place, List<string>> _added = [];
    private readonly SortedDictionary<string, StringBuilder> _appended = new(StringComparer.Ordinal);
    private readonly HashSet<ElementId> _rewritten = [];

    private ProjectUpdater(ProjectCompilation project, ModelComparison comparison, Model wanted, ImmutableArray<ElementProperty> ignored, IEnumerable<SourceLocation> errors, int postgresVersion, Func<string, bool> isTaken, CancellationToken cancellationToken)
    {
        (_project, _isTaken, _cancellationToken) = (project, isTaken, cancellationToken);
        _before = project.GetResult(cancellationToken).Model;
        FindStatements();
        _wrong = [.. errors.SelectMany(FindElements).Distinct().Order()];
        _after = Merge(_before, comparison, ignored, [.. _wrong.Where(id => wanted.Find(id) is null)]);
        (_old, _new) = (ProjectWriter.CreateContext(_before, postgresVersion), ProjectWriter.CreateContext(_after, postgresVersion));
    }

    /// <summary>Finds what to change. Nothing is written.</summary>
    /// <param name="project">The project, without errors.</param>
    /// <param name="wanted">What the scripts must say.</param>
    /// <param name="isDatabase">Whether this comes from a database. It has more than a project has to say.</param>
    /// <param name="options">What a comparison ignores: the scripts keep it.</param>
    /// <param name="postgresVersion">The PostgreSQL major version of the project.</param>
    /// <param name="isTaken">Whether a file that the project does not have is there: it is not touched.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public static ProjectUpdate Update(ProjectCompilation project, Model wanted, bool isDatabase, OptionSet options, int postgresVersion, Func<string, bool> isTaken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(options);
        var current = project;
        ImmutableArray<ReportedDifference> left = [];
        for (var pass = 0; pass < MaximumPasses; pass++)
        {
            // What a partition or a view takes from another object only differs once this one is right.
            var comparison = ModelComparer.Compare(ElementKinds.All, wanted, current.GetResult(cancellationToken).Model, options, isSourceDatabase: isDatabase);
            left = comparison.Differences;
            var errors = current.GetResult(cancellationToken).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Location).OfType<SourceLocation>().ToList();
            if (left.IsEmpty && errors.Count == 0)
            {
                break;
            }

            var next = Apply(current, comparison, wanted, [.. options.IgnoredProperties], errors, keepsMore: pass < MaximumPasses - 2, postgresVersion, isTaken, cancellationToken);
            if (errors.Count == 0 && ReferenceEquals(next, current))
            {
                break;
            }

            current = next;
        }

        var files = ImmutableArray.CreateBuilder<FileUpdate>();
        var (before, after) = (project.Paths.ToHashSet(StringComparer.Ordinal), current.Paths.ToHashSet(StringComparer.Ordinal));
        foreach (var path in before.Union(after).Order(StringComparer.Ordinal))
        {
            var (old, text) = (before.Contains(path) ? project.GetText(path)!.Text : null, after.Contains(path) ? current.GetText(path)!.Text : null);
            if (old != text)
            {
                files.Add(new(path, old is null ? FileUpdateKind.Create : text is null ? FileUpdateKind.Delete : FileUpdateKind.Alter, text ?? ""));
            }
        }

        return new(files.ToImmutable(), current, left);
    }

    /// <param name="project">The project so far.</param>
    /// <param name="comparison">The Differences to write.</param>
    /// <param name="wanted">What the scripts must say.</param>
    /// <param name="ignored">What new elements do not say.</param>
    /// <param name="errors">Where a statement does not fit any more: what it is about is written again.</param>
    /// <param name="keepsMore">Whether these statements still say what only the project knows. This can be what is wrong.</param>
    /// <param name="postgresVersion">The PostgreSQL major version of the project.</param>
    /// <param name="isTaken">Whether a file that the project does not have is there: it is not touched.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    private static ProjectCompilation Apply(ProjectCompilation project, ModelComparison comparison, Model wanted, ImmutableArray<ElementProperty> ignored, List<SourceLocation> errors, bool keepsMore, int postgresVersion, Func<string, bool> isTaken, CancellationToken cancellationToken)
    {
        var updater = new ProjectUpdater(project, comparison, wanted, ignored, errors, postgresVersion, isTaken, cancellationToken);
        foreach (var difference in comparison.Differences.Select(item => item.Difference))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (difference.Kind == DifferenceKind.Drop)
            {
                updater.Remove(difference.Target!);
            }
            else if (difference.Kind == DifferenceKind.Alter)
            {
                updater.Change(updater._before.Find(difference.Id)!, updater._after.Find(difference.Id)!);
            }
        }

        foreach (var id in updater._wrong)
        {
            if (wanted.Find(id) is { } element)
            {
                updater.Repair(keepsMore && updater._after.Find(id) is { } own ? own : element, element);
            }
            else
            {
                updater.Remove(updater._before.Find(id)!);
            }
        }

        updater.Create(comparison.Differences.Where(item => item.Difference.Kind == DifferenceKind.Create).Select(item => updater._after.Find(item.Difference.Id)).OfType<Element>());
        return updater.Finish();
    }

    /// <summary>The project with the Differences. What does not differ stays as the project says it.</summary>
    private static Model Merge(Model before, ModelComparison comparison, ImmutableArray<ElementProperty> ignored, ImmutableArray<ElementId> dropped)
    {
        var source = comparison.Context.Source;
        var elements = before.Elements.ToDictionary(element => element.Id);
        var changed = new HashSet<ElementId>(dropped);
        foreach (var id in dropped)
        {
            elements.Remove(id);
        }

        foreach (var difference in comparison.Differences.Select(item => item.Difference))
        {
            changed.Add(difference.Id);
            if (difference.Kind == DifferenceKind.Drop)
            {
                elements.Remove(difference.Id);
                continue;
            }

            elements[difference.Id] = difference.Kind == DifferenceKind.Create ? ProjectWriter.Without(difference.Source!, ignored) : Combine(difference).Build();
        }

        return Model.Create(elements.Values,
        [
            .. source.Dependencies.Dependencies.Where(dependency => source.TopLevelOf(dependency.Dependent) is var id && changed.Contains(id) && elements.ContainsKey(id)),
            .. before.Dependencies.Dependencies.Where(dependency => before.TopLevelOf(dependency.Dependent) is var id && !changed.Contains(id) && elements.ContainsKey(id)),
        ]);

        ElementBuilder Combine(Difference difference)
        {
            var (wanted, builder) = (difference.Source!, difference.Target!.ToBuilder());
            var others = ElementKinds.All.PartsOf(difference.Id.Kind).SelectMany(part => part.Properties).Where(property => property.Comparison == PropertyComparison.NotCompared);
            foreach (var property in difference.Properties.Select(item => item.Property).Concat(difference.Properties.IsEmpty ? [] : others))
            {
                builder.CopyFrom(wanted, property);
            }

            foreach (var child in difference.Children)
            {
                builder.RemoveChild(child.Id);
                if (child.Kind != DifferenceKind.Drop)
                {
                    builder.AddChild(child.Kind == DifferenceKind.Create ? ProjectWriter.Without(child.Source!, ignored).ToBuilder() : Combine(child));
                }
            }

            // A place among the others means nothing alone, so it is not a Difference.
            if (!difference.Properties.IsEmpty || difference.Children.Any(child => child.Kind != DifferenceKind.Alter))
            {
                foreach (var child in builder.Children.Where(child => wanted.Children.Any(other => other.Id.Equals(child.Id))).ToArray())
                {
                    var other = wanted.Children.First(other => other.Id.Equals(child.Id));
                    if (!Equals(child.ImpliedBy, other.ImpliedBy))
                    {
                        builder.RemoveChild(child.Id);
                        builder.AddChild(other.ToBuilder());
                        continue;
                    }

                    foreach (var property in ElementKinds.All.PartsOf(child.Id.Kind).SelectMany(part => part.Properties).Where(property => property.Comparison == PropertyComparison.NotCompared))
                    {
                        child.CopyFrom(other, property);
                    }
                }
            }

            return builder;
        }
    }

    private void FindStatements()
    {
        foreach (var element in _before.Elements.OrderBy(element => element.Origin?.Span.Start))
        {
            if (element is { Provider: null, Origin: { } origin } && Find(origin) is { } place && _users.TryGetValue(place, out var others))
            {
                _bringers.Add(element.Id, others.First());
                continue;
            }

            Define(element, null);
        }

        foreach (var other in _project.GetResult(_cancellationToken).OtherStatements)
        {
            if (Find(other.Origin) is { } place && UnitOf(other.Element) is { } unit)
            {
                Add(other.IsDefinition ? _definitions : _supplements, unit, place);
            }
        }

        void Define(Element element, Place? parent)
        {
            var place = element is { Provider: null, ImpliedBy: null, Origin: { } origin } ? Find(origin) : null;
            if (place is not null && place != parent)
            {
                Add(_definitions, element.Id, place);
            }

            foreach (var child in element.Children)
            {
                Define(child, place ?? parent);
            }
        }

        void Add(Dictionary<ElementId, List<Place>> places, ElementId unit, Place place)
        {
            if (!places.TryGetValue(unit, out var known))
            {
                places.Add(unit, known = []);
            }

            if (!known.Contains(place))
            {
                known.Add(place);
            }

            if (!_users.TryGetValue(place, out var users))
            {
                _users.Add(place, users = []);
            }

            users.Add(unit);
        }
    }

    /// <summary>What the statement at a place is about.</summary>
    private IEnumerable<ElementId> FindElements(SourceLocation location) =>
        Find(location) is { } place && _users.TryGetValue(place, out var users) ? users.Select(_before.TopLevelOf).ToArray() : [];

    private Place? Find(SourceLocation origin) =>
        Parse(origin.Path).Statements.FirstOrDefault(statement => statement.Span.Start <= origin.Span.Start && origin.Span.Start < statement.Span.End) is { } found ? new(origin.Path, found.Span) : null;

    private ParsedScript Parse(string path)
    {
        if (!_scripts.TryGetValue(path, out var script))
        {
            _scripts.Add(path, script = PostgresSqlParser.Instance.ParseScript(_project.GetText(path)!));
        }

        return script;
    }

    /// <summary>The nearest element that has its own statement in the project.</summary>
    private ElementId? UnitOf(ElementId id)
    {
        for (var current = id; current is not null; current = _before.ParentOf(current)?.Id)
        {
            if (_definitions.ContainsKey(current) || _bringers.ContainsKey(current))
            {
                return current;
            }
        }

        return null;
    }

    private void Remove(Element element)
    {
        foreach (var unit in element.SelfAndDescendants().Select(part => part.Id).Where(id => _definitions.ContainsKey(id) || _bringers.ContainsKey(id)))
        {
            _rewritten.Add(unit);
            Remove(_definitions.GetValueOrDefault(unit) ?? []);
            Remove(_supplements.GetValueOrDefault(unit) ?? []);
            foreach (var brought in BroughtBy(unit))
            {
                AddAfter(unit, UnitsOf(brought, _new).Values.SelectMany(statements => statements.Definitions));
            }
        }

        if (_bringers.TryGetValue(element.Id, out var bringer) && _after.Find(_before.TopLevelOf(bringer)) is { } owner)
        {
            SpellOut(bringer, UnitsOf(owner, _new)[bringer].Definitions);
        }
    }

    private IEnumerable<Element> BroughtBy(ElementId unit) => _bringers.Where(pair => pair.Value.Equals(unit)).Select(pair => _after.Find(pair.Key)).OfType<Element>();

    /// <summary>Removes statements. What they also say about other elements is written again.</summary>
    private void Remove(IEnumerable<Place> places)
    {
        foreach (var place in places.Where(_removed.Add))
        {
            foreach (var other in _users[place].Where(user => !_rewritten.Contains(user)).Order().ToArray())
            {
                if (_after.Find(_before.TopLevelOf(other)) is { } element && _after.Find(other) is not null)
                {
                    var statements = UnitsOf(element, _new).GetValueOrDefault(other) ?? new([], []);
                    ReplaceSupplements(other, statements.Supplements);
                }
            }
        }
    }

    /// <summary>Writes again what still has a place in the project, but not as it is written.</summary>
    /// <param name="after">The element with what the project alone says about it, such as its owner.</param>
    /// <param name="wanted">The element as it must be.</param>
    private void Repair(Element after, Element wanted)
    {
        var (known, statements) = (UnitsOf(after, _new), UnitsOf(wanted, _new));
        foreach (var (unit, own) in statements.Where(pair => _definitions.ContainsKey(pair.Key)))
        {
            SpellOut(unit, own.Definitions);
            if (!_rewritten.Contains(unit))
            {
                ReplaceSupplements(unit, (known.GetValueOrDefault(unit) ?? own).Supplements);
            }
        }
    }

    private void Change(Element before, Element after)
    {
        var (old, wanted) = (UnitsOf(before, _old), UnitsOf(after, _new));
        foreach (var (unit, _) in old.Where(pair => !wanted.ContainsKey(pair.Key)))
        {
            if (_before.Find(unit) is { } element)
            {
                Remove(element);
            }
        }

        if (_bringers.TryGetValue(before.Id, out var bringer))
        {
            if (!old[before.Id].Definitions.SequenceEqual(wanted[before.Id].Definitions) && _after.Find(_before.TopLevelOf(bringer)) is { } owner)
            {
                SpellOut(bringer, UnitsOf(owner, _new)[bringer].Definitions);
            }

            if (!old[before.Id].Supplements.SequenceEqual(wanted[before.Id].Supplements))
            {
                ReplaceSupplements(before.Id, wanted[before.Id].Supplements);
            }

            return;
        }

        foreach (var (unit, statements) in wanted)
        {
            if (!old.TryGetValue(unit, out var known) || !_definitions.TryGetValue(unit, out var places))
            {
                AddAfter(before.Id, statements.All);
                continue;
            }

            if (!known.Definitions.SequenceEqual(statements.Definitions))
            {
                SpellOut(unit, statements.Definitions);
                Remove(places.Skip(1));
            }

            if (!known.Supplements.SequenceEqual(statements.Supplements) && !_rewritten.Contains(unit))
            {
                ReplaceSupplements(unit, statements.Supplements);
            }
        }

    }

    /// <summary>Writes the definition of an element again.</summary>
    private void SpellOut(ElementId unit, IEnumerable<string> definitions)
    {
        if (!_replaced.TryAdd(_definitions[unit][0], string.Join(";\n\n", definitions)))
        {
            return;
        }

        // "serial" made a sequence without a word, and the new text only names it.
        foreach (var brought in BroughtBy(unit))
        {
            AddAfter(unit, UnitsOf(brought, _new).Values.SelectMany(statements => statements.Definitions));
        }
    }

    private void ReplaceSupplements(ElementId unit, IEnumerable<string> statements)
    {
        _rewritten.Add(unit);
        AddAfter(unit, statements);
        Remove(_supplements.GetValueOrDefault(unit) ?? []);
    }

    /// <summary>Adds statements after the definition of an element, or after the comments and the rights that it keeps.</summary>
    private void AddAfter(ElementId unit, IEnumerable<string> statements)
    {
        var all = statements.ToList();
        if (all.Count == 0)
        {
            return;
        }

        var definition = _definitions[_bringers.GetValueOrDefault(unit, unit)][0];
        var last = _supplements.GetValueOrDefault(unit)?.Where(place => place.Path == definition.Path && place.Span.Start > definition.Span.Start).MaxBy(place => place.Span.Start) ?? definition;
        if (!_added.TryGetValue(last, out var added))
        {
            _added.Add(last, added = []);
        }

        added.AddRange(all);
    }

    /// <summary>The statements of an element and of its parts, by the part that each one creates.</summary>
    private static Dictionary<ElementId, Statements> UnitsOf(Element element, PlanningContext context)
    {
        var all = ProjectWriter.StatementsOf(element, context).ToList();
        if (ElementKinds.All.Get(element.Id.Kind).HasSeveralDefinitions)
        {
            return new() { [element.Id] = new([.. all.Select(statement => statement.Sql)], []) };
        }

        // Something that is created disabled takes two statements.
        var units = new Dictionary<ElementId, Statements>();
        var others = new List<(Operation Operation, string Sql)>();
        foreach (var statement in all)
        {
            if (statement.Operation.Kind != OperationKind.Create || !units.TryAdd(statement.Operation.Element, new([statement.Sql], [])))
            {
                others.Add(statement);
            }
        }

        foreach (var (operation, sql) in others)
        {
            var unit = units.ContainsKey(operation.Element) ? operation.Element : element.Id;
            if (!units.TryGetValue(unit, out var statements))
            {
                units.Add(unit, statements = new([], []));
            }

            statements.Supplements.Add(sql);
        }

        return units;
    }

    private void Create(IEnumerable<Element> created)
    {
        var paths = new Lazy<Func<ElementId, string>>(ChoosePaths);
        foreach (var element in ProjectWriter.Sort(created))
        {
            var text = string.Join("\n", ProjectWriter.StatementsOf(element, _new).Select(statement => statement.Sql + ";\n"));
            var home = ProjectWriter.HomeOf(_after, element.Id);
            var path = !home.Equals(element.Id) && _definitions.TryGetValue(home, out var places) ? places[0].Path : paths.Value(home);
            if (text.Length > 0)
            {
                if (!_appended.TryGetValue(path, out var appended))
                {
                    _appended.Add(path, appended = new());
                }

                appended.Append(appended.Length > 0 ? "\n" : "").Append(text);
            }
        }
    }

    /// <summary>Puts new files where the ones of the project are.</summary>
    private Func<ElementId, string> ChoosePaths()
    {
        var known = _definitions.Where(pair => _before.TopLevelOf(pair.Key).Equals(pair.Key)).Select(pair => (Home: ProjectWriter.HomeOf(_before, pair.Key), pair.Value[0].Path)).ToList();
        var layout = Enum.GetValues<ImportLayout>().MaxBy(layout =>
        {
            var paths = new ScriptPaths(layout);
            return known.Count(item => string.Equals(paths.PathOf(item.Home), item.Path, StringComparison.OrdinalIgnoreCase));
        });
        var chosen = new ScriptPaths(layout, path => !_project.Paths.Contains(path, StringComparer.OrdinalIgnoreCase) && _isTaken(path));
        return id =>
        {
            // On some systems, two names that only differ by their case are the same file.
            var path = chosen.PathOf(id);
            return _project.Paths.FirstOrDefault(other => string.Equals(other, path, StringComparison.OrdinalIgnoreCase)) ?? path;
        };
    }

    private ProjectCompilation Finish()
    {
        var project = _project;
        var existing = project.Paths.ToHashSet(StringComparer.Ordinal);
        var changed = _removed.Concat(_replaced.Keys).Concat(_added.Keys).Select(place => place.Path).Concat(_appended.Keys).ToImmutableSortedSet(StringComparer.Ordinal);
        foreach (var path in changed)
        {
            var before = existing.Contains(path) ? project.GetText(path)!.Text : "";
            var text = Write(path, before);
            if (text == before)
            {
                continue;
            }

            project = !existing.Contains(path) ? project.WithAddedFile(path, SourceText.From(text))
                : string.IsNullOrWhiteSpace(text) ? project.WithRemovedFile(path)
                : project.WithChangedFile(path, SourceText.From(text));
        }

        return project;
    }

    private string Write(string path, string text)
    {
        var line = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var result = new StringBuilder(text);
        foreach (var place in _removed.Concat(_replaced.Keys).Concat(_added.Keys).Where(place => place.Path == path).Distinct().OrderByDescending(place => place.Span.Start))
        {
            var end = FindSemicolon(path, place.Span.End);
            var added = _added.GetValueOrDefault(place) ?? [];
            if (!_removed.Contains(place))
            {
                if (added.Count > 0)
                {
                    result.Insert(end ?? place.Span.End, Lines((end is null ? ";" : "") + string.Concat(added.Select(sql => $"\n\n{sql};"))));
                }

                if (_replaced.TryGetValue(place, out var replaced))
                {
                    result.Remove(place.Span.Start, place.Span.Length).Insert(place.Span.Start, Lines(replaced));
                }

                continue;
            }

            var (start, stop) = (place.Span.Start, end ?? place.Span.End);
            if (added.Count > 0)
            {
                result.Remove(start, stop - start).Insert(start, Lines(string.Join("\n\n", added.Select(sql => sql + ";"))));
                continue;
            }

            // Its line goes too when nothing else is on it, with the empty lines that were before it.
            var first = start;
            while (first > 0 && text[first - 1] is ' ' or '\t')
            {
                first--;
            }

            var last = stop;
            while (last < text.Length && text[last] is ' ' or '\t' or '\r')
            {
                last++;
            }

            if ((first == 0 || text[first - 1] == '\n') && (last == text.Length || text[last] == '\n'))
            {
                (start, stop) = (first, Math.Min(last + 1, text.Length));
                while (start > 0 && IsEmptyLineBefore(text, start, out var previous))
                {
                    start = previous;
                }
            }

            result.Remove(start, stop - start);
        }

        if (_appended.TryGetValue(path, out var appended))
        {
            var kept = result.ToString().TrimEnd();
            var isEnded = Parse(kept).Statements is not [.., var final] || FindSemicolonIn(kept, final.Span.End) is not null;
            result.Clear().Append(kept).Append(kept.Length == 0 ? "" : isEnded ? line + line : line + ";" + line + line).Append(Lines(appended.ToString()));
        }

        // The first statement of the file went away with what was before it.
        return result.ToString() is var final2 && _removed.Any(place => place.Path == path) ? final2.TrimStart('\r', '\n') : final2;

        string Lines(string sql) => line == "\n" ? sql : ReadableSql.WithCarriageReturns(sql);

        static ParsedScript Parse(string sql) => PostgresSqlParser.Instance.ParseScript(SourceText.From(sql));
    }

    private static bool IsEmptyLineBefore(string text, int start, out int previous)
    {
        previous = start - 1;
        while (previous > 0 && text[previous - 1] is ' ' or '\t' or '\r')
        {
            previous--;
        }

        return text[start - 1] == '\n' && (previous == 0 || text[previous - 1] == '\n');
    }

    private int? FindSemicolon(string path, int position) => FindSemicolonIn(Parse(path).Source.Text, position);

    /// <summary>Where the semicolon of a statement ends. A comment can be before it.</summary>
    private static int? FindSemicolonIn(string text, int position)
    {
        while (position < text.Length)
        {
            if (text[position] == ';')
            {
                return position + 1;
            }

            if (string.CompareOrdinal(text, position, "--", 0, 2) == 0)
            {
                position = text.IndexOf('\n', position) is >= 0 and var end ? end : text.Length;
            }
            else if (string.CompareOrdinal(text, position, "/*", 0, 2) == 0)
            {
                position = text.IndexOf("*/", position, StringComparison.Ordinal) is >= 0 and var end ? end + 1 : text.Length;
            }
            else if (!char.IsWhiteSpace(text[position]))
            {
                return null;
            }

            position++;
        }

        return null;
    }

    private sealed record Place(string Path, TextSpan Span);

    private sealed record Statements(List<string> Definitions, List<string> Supplements)
    {
        public IEnumerable<string> All => Definitions.Concat(Supplements);
    }
}
