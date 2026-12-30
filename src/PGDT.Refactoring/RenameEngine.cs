using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using PGDT.Comparison;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.Refactoring;

/// <summary>
/// Finds what to change in the scripts of a project when something gets another name. The Model after the rename is
/// known (<see cref="ModelRenamer"/>): the engine tries the places that have the old name, compiles, and compares,
/// until the scripts give this Model. No element kind has to say where its names can be, and what the engine gives is
/// proven right.
/// </summary>
public sealed partial class RenameEngine
{
    /// <summary>PGDT3017: a rename that the scripts cannot have.</summary>
    public static readonly DiagnosticDescriptor CannotRename = new("PGDT3017", DiagnosticSeverity.Error);

    /// <summary>PGDT3018: a text that has the old name, and that nothing can check.</summary>
    public static readonly DiagnosticDescriptor ToReview = new("PGDT3018", DiagnosticSeverity.Info);

    // More than the places that have the same name in a statement, which are tried in all statements at once.
    private const int MaximumPasses = 5;
    private const int MaximumSingleTries = 300;

    // An element that is missing counts more than any number of errors, which count more than any difference of text.
    private const long MissingWeight = 100_000_000;
    private const long ErrorWeight = 100_000;

    private readonly ElementKindRegistry _kinds;
    private readonly ProjectCompilation _original;
    private readonly CancellationToken _cancellationToken;
    private readonly Dictionary<string, ParsedScript> _scripts;
    private readonly HashSet<ElementId> _changed;
    private readonly Model _expected;

    // The element that has the new name, or that contains what has it.
    private readonly ElementId _renamed;
    private readonly HashSet<NameChange> _changes = [];
    private readonly Dictionary<Place, Candidate> _candidates = [];
    private readonly Dictionary<Place, ImmutableArray<TextSpan>> _declaredTypes = [];
    private ProjectCompilation _current;

    private RenameEngine(ElementKindRegistry kinds, ProjectCompilation project, Model model, Model expected, IReadOnlyDictionary<ElementId, ElementId> newIds, ElementId renamed, bool isPart, CancellationToken cancellationToken)
    {
        (_kinds, _original, _current, _expected, _renamed, _cancellationToken) = (kinds, project, project, expected, renamed, cancellationToken);
        _scripts = project.Paths.ToDictionary(path => path, path => PostgresSqlParser.Instance.ParseScript(project.GetText(path)!));
        _changed = [.. model.Elements.SelectMany(element => element.SelfAndDescendants())
            .Where(element => newIds.ContainsKey(element.Id) || !element.Equals(expected.Find(newIds.GetValueOrDefault(element.Id, element.Id)))).Select(element => element.Id)];

        // Only the compiler knows which texts are values of an enumeration.
        Relevant = isPart ? [.. _scripts.SelectMany(script => Enumerable.Range(0, script.Value.Statements.Count).Select(index => new Place(script.Key, index)))] : [.. _changed.Select(model.Find).OfType<Element>().Where(element => element.Origin is not null).Select(element => StatementAt(element.Origin!.Path, element.Origin.Span.Start))];

        // A comment or a grant defines nothing, and can be about anything.
        var defining = model.Elements.SelectMany(element => element.SelfAndDescendants()).Where(element => element is { Origin: not null, Provider: null })
            .Select(element => StatementAt(element.Origin!.Path, element.Origin.Span.Start)).ToHashSet();
        Relevant.UnionWith(_scripts.SelectMany(script => Enumerable.Range(0, script.Value.Statements.Count).Select(index => new Place(script.Key, index))).Where(place => !defining.Contains(place)));
    }

    /// <summary>The statements where something can have to change.</summary>
    private HashSet<Place> Relevant { get; }

    private string TextNow(string path) => _current.GetText(path)!.Text;

    /// <summary>Finds what to change.</summary>
    /// <param name="kinds">The kinds of the project.</param>
    /// <param name="project">The project, without errors.</param>
    /// <param name="from">What gets another name: an element, or a part of one (<see cref="IPartRenamer"/>).</param>
    /// <param name="to">Its new id: another name, or another schema.</param>
    /// <param name="otherScripts">What the project runs and does not compile, where the old name is only looked for.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public static RenameResult Rename(
        ElementKindRegistry kinds, ProjectCompilation project, ElementId from, ElementId to, IEnumerable<KeyValuePair<string, SourceText>>? otherScripts = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var result = project.GetResult(cancellationToken);
        if (FindProblem(kinds, project, result, from, to) is { } problem)
        {
            return Refuse(problem);
        }

        Model model, expected;
        IReadOnlyDictionary<ElementId, ElementId> newIds;
        try
        {
            model = ModelRenamer.ReadTexts(kinds, result.Model);
            expected = ModelRenamer.Rename(kinds, model, from, to, out newIds);
        }
        catch (InvalidOperationException)
        {
            return Refuse(RefactoringMessages.RenameTaken(to));
        }

        var engine = new RenameEngine(kinds, project, model, expected, newIds, expected.TopLevelOf(kinds.OwnerOf(to) ?? to), kinds.FindPart(from.Kind) is not null, cancellationToken);
        return engine.Run(NameChange.Create(kinds, from, to), newIds) is { } found
            ? found with { Diagnostics = [.. engine.FindTexts(from, found.Edits, otherScripts ?? [])] }
            : Refuse(RefactoringMessages.RenameNoEdit());

        RenameResult Refuse(Message reason) => new([], [], [new(CannotRename, null, RefactoringMessages.PGDT3017(from, reason))]);
    }

    /// <summary>What is wrong with a new name, wherever it is.</summary>
    /// <returns><see langword="null"/> when nothing is.</returns>
    public static Message? FindProblem(ElementId to)
    {
        ArgumentNullException.ThrowIfNull(to);
        var name = to.Name.Name;
        return SqlIdentifier.IsTooLong(name) ? RefactoringMessages.RenameTooLong(name, Encoding.UTF8.GetByteCount(name), SqlIdentifier.MaximumBytes) : null;
    }

    private static Message? FindProblem(ElementKindRegistry kinds, ProjectCompilation project, CompilationResult result, ElementId from, ElementId to)
    {
        var owner = kinds.OwnerOf(from);
        var element = result.Model.Find(owner ?? from);
        var renamer = kinds.FindRenamer(from.Kind);
        var isMove = from.Name.Name == to.Name.Name;
        return result.HasErrors ? RefactoringMessages.RenameProjectErrors()
            : renamer?.IsNamespace == true && project.SearchPath.Contains(from.Name.Name) ? RefactoringMessages.RenameSearchPath(from.Name.Name)
            : element is null || (owner is not null && !kinds.FindPart(from.Kind)!.GetPartNames(element).Contains(from.Name.Name)) ? RefactoringMessages.RenameNotFound()
            : renamer is null && owner is null ? RefactoringMessages.RenameUnknownKind(from.Kind)
            : element.Provider is { } provider ? RefactoringMessages.RenameProvided(provider.Name)
            : !IsNamed(element, path => project.GetText(path)!.Text) ? RefactoringMessages.RenameNoName()
            : isMove && renamer?.CanMove(element) != true ? RefactoringMessages.RenameCannotMove()
            : from.Name.Parts.Length == 2 && !HasSchema(to.Name.Parts[0]) ? RefactoringMessages.RenameNoSchema(to.Name.Parts[0])
            : FindProblem(to) is { } tooLong ? tooLong
            : IsTaken() ? RefactoringMessages.RenameTaken(to)
            : null;

        bool HasSchema(string schema) => schema == from.Name.Parts[0] || kinds.OfType<IElementKind>().Any(kind => kinds.FindRenamer(kind.Id)?.IsNamespace == true
            && new ElementId(kind.Id, new([schema])) is var id && (result.Model.Find(id) is not null || kind.IsInNewDatabase(id)));

        // Two kinds can share their names: no index can have the name of a table. Functions share one when their arguments differ.
        bool IsTaken()
        {
            if (owner is not null)
            {
                return false;
            }

            var scope = kinds.Get(to.Kind).NameScope;
            return result.Model.Elements.SelectMany(other => other.SelfAndDescendants()).Any(other =>
                (kinds.Get(other.Id.Kind).NameScope == scope && other.Id.Name.Equals(to.Name) && (to.Signature is null || other.Id.Signature is null || other.Id.Signature == to.Signature))
                || kinds.Get(other.Id.Kind).GetOtherNames(other).Any(name => name.Scope == scope && name.Name.Equals(to.Name)));
        }
    }

    /// <summary>Whether the name is in the script. A constraint without a name and the sequence of a serial column have none there.</summary>
    private static bool IsNamed(Element element, Func<string, string> getText)
    {
        if (element.IsNameGenerated || element.Origin is not { } origin)
        {
            return false;
        }

        // The place is the name itself, or the word CONSTRAINT before it.
        var match = NameAtPlace().Match(getText(origin.Path), origin.Span.Start);
        return match.Success && QualifiedName.TryParse(match.Groups["name"].Value, out var name) && name.Name == element.Id.Name.Name;
    }

    [GeneratedRegex("""\G(?:CONSTRAINT\s+)?(?<name>(?:"(?:[^"]|"")+"|[\w$]+)(?:\s*\.\s*(?:"(?:[^"]|"")+"|[\w$]+))*)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NameAtPlace();

    private RenameResult? Run(NameChange change, IReadOnlyDictionary<ElementId, ElementId> newIds)
    {
        AddCandidates(change);

        // What goes to another schema with it, and the other names that all of them have: the ones of indexes, which are
        // in the schema, or the multirange of a range.
        foreach (var (from, to) in newIds.Where(_ => change.From.Name.Parts.Length > 1))
        {
            var kind = _kinds.Get(from.Kind);
            var others = kind.GetOtherNames(_original.GetResult(_cancellationToken).Model.Find(from)!).Zip(kind.GetOtherNames(_expected.Find(to)!), (old, @new) => (From: old.Name, To: @new.Name));
            foreach (var (old, @new) in others.Append((from.Name, to.Name)).Where(pair => pair.Item1.Parts.Length == 2 && !pair.Item1.Equals(pair.Item2)))
            {
                AddCandidates(new(new(from.Kind, old), new(to.Kind, @new), IsLabel: false));
            }
        }

        var best = Evaluate();
        TryAllAgain(ref best);

        // One change after the other finds nothing when a statement needs two of them at once.
        foreach (var isOn in (bool[])[false, true])
        {
            TryFrom(isOn, ref best);
        }

        TryEach(ref best);
        if (best.Total > 0)
        {
            return null;
        }

        var tries = MaximumSingleTries;
        best = Simplify(best, [.. _candidates.Values.Where(candidate => candidate.IsOn && !candidate.IsLikely)], ref tries);
        return new(
            [.. _candidates.Values.Where(candidate => candidate.IsOn).Select(candidate => candidate.Edit).OrderBy(edit => edit.Path, StringComparer.Ordinal).ThenBy(edit => edit.Span)],
            [(change.From, change.To), .. best.Generated],
            []);
    }

    /// <summary>Changes all the places of the statements that are not right, or none of them, and goes on from there.</summary>
    private void TryFrom(bool isOn, ref Evaluation best)
    {
        if (best.Total == 0)
        {
            return;
        }

        var before = _candidates.Values.Select(candidate => (Candidate: candidate, candidate.IsOn)).ToList();
        foreach (var (candidate, _) in before)
        {
            candidate.IsOn = best.Scores.GetValueOrDefault(candidate.Statement) > 0 ? isOn : candidate.IsOn;
        }

        var found = Evaluate();
        TryAllAgain(ref found);
        if (found.Total < best.Total)
        {
            best = found;
            return;
        }

        foreach (var (candidate, wasOn) in before)
        {
            candidate.IsOn = wasOn;
        }

        best = Evaluate();
    }

    private void TryAllAgain(ref Evaluation best)
    {
        for (var pass = 0; pass < MaximumPasses && best.Total > 0 && TryAll(ref best); pass++)
        {
        }
    }

    /// <summary>
    /// Changes one place in each statement that is not right, all at once, and keeps what makes its statement better.
    /// </summary>
    private bool TryAll(ref Evaluation best)
    {
        var isBetter = false;
        var tried = new HashSet<Candidate>();
        while (true)
        {
            var scores = best.Scores;
            List<Candidate> next = [.. _candidates.Values.Where(candidate => scores.GetValueOrDefault(candidate.Statement) > 0 && !tried.Contains(candidate))
                .GroupBy(candidate => candidate.Statement).Select(group => group.First())];
            if (next.Count == 0)
            {
                return isBetter;
            }

            next.ForEach(candidate => candidate.IsOn = !candidate.IsOn);
            tried.UnionWith(next);
            var after = Evaluate();
            var worse = next.Where(candidate => after.Scores.GetValueOrDefault(candidate.Statement) >= scores[candidate.Statement]).ToList();
            worse.ForEach(candidate => candidate.IsOn = !candidate.IsOn);
            if (worse.Count < next.Count)
            {
                isBetter = true;
                best = worse.Count == 0 ? after : Evaluate();
            }
        }
    }

    /// <summary>For what a statement changes in another one: a comment is wrong where its element is.</summary>
    private void TryEach(ref Evaluation best)
    {
        foreach (var candidate in _candidates.Values.Take(MaximumSingleTries).ToList())
        {
            if (best.Total == 0)
            {
                return;
            }

            candidate.IsOn = !candidate.IsOn;
            if (Evaluate() is var after && after.Total < best.Total)
            {
                best = after;
            }
            else
            {
                candidate.IsOn = !candidate.IsOn;
            }
        }
    }

    /// <summary>
    /// Takes back the changes that are not needed: many statements change at once, and one can look right because of
    /// another. <c>t.id</c> can stay when <c>t</c> goes to another schema.
    /// </summary>
    private Evaluation Simplify(Evaluation best, ImmutableArray<Candidate> candidates, ref int tries)
    {
        if (candidates.IsEmpty || tries-- <= 0)
        {
            return best;
        }

        foreach (var candidate in candidates)
        {
            candidate.IsOn = false;
        }

        if (Evaluate() is { Total: 0 } simpler)
        {
            return simpler;
        }

        foreach (var candidate in candidates)
        {
            candidate.IsOn = true;
        }

        var middle = candidates.Length / 2;
        return middle == 0 ? best : Simplify(Simplify(best, candidates[..middle], ref tries), candidates[middle..], ref tries);
    }

    /// <summary>Compiles the scripts with the changes that are on, and says how far they are from what is expected.</summary>
    private Evaluation Evaluate()
    {
        while (true)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var edits = _candidates.Values.Where(candidate => candidate.IsOn).ToLookup(candidate => candidate.Edit.Path, candidate => candidate.Edit);
            foreach (var (path, script) in _scripts)
            {
                var text = RenameResult.Apply(script.Source.Text, edits[path]);
                if (_current.GetText(path)!.Text != text)
                {
                    _current = _current.WithChangedFile(path, SourceText.From(text));
                }
            }

            var result = _current.GetResult(_cancellationToken);
            var current = ModelRenamer.ReadTexts(_kinds, result.Model);
            var (expected, generated) = FollowGeneratedNames(current, path => edits[path]);
            var count = _candidates.Count;
            foreach (var (from, to) in generated)
            {
                AddCandidates(NameChange.Create(_kinds, from, to), from);
            }

            if (_candidates.Count == count)
            {
                return Score(result, current, expected, generated, path => edits[path]);
            }
        }
    }

    /// <summary>
    /// A name that PostgreSQL makes, such as <c>order_pkey</c>, comes from other names. The scripts now give another one,
    /// but a database keeps the old one: it is one more rename. The same is true of the columns of a view.
    /// </summary>
    private (Model Expected, ImmutableArray<(ElementId From, ElementId To)> Generated) FollowGeneratedNames(Model current, Func<string, IEnumerable<TextEdit>> edits)
    {
        var generated = ImmutableArray.CreateBuilder<(ElementId, ElementId)>();
        var expected = _expected;
        var missing = Generated(expected, current, path => _scripts[path].Source.Text, _ => []).ToLookup(item => item.Key, item => item.Id);
        foreach (var added in Generated(current, expected, TextNow, edits).GroupBy(item => item.Key, item => item.Id))
        {
            // The column of a view has the name of the one that it reads, or of the function that it calls, unless the query gives it another one.
            var copies = missing[added.Key].SelectMany(old => added.Where(@new => _changes.Any(change => change.From.Name.Name == old.Name.Name && change.To.Name.Name == @new.Name.Name)
                && old.Name.Qualifier!.Equals(@new.Name.Qualifier)).Select(@new => (old, @new))).ToList();
            foreach (var (from, to) in copies.Count > 0 ? copies : missing[added.Key].Where(id => IsNamedAfter(expected, id)).Zip(added))
            {
                // The column of a partition already followed the one of its table.
                if (expected.Find(from) is null)
                {
                    continue;
                }

                try
                {
                    expected = ModelRenamer.Rename(_kinds, expected, from, to, out _);
                    generated.Add((from, to));
                }
                catch (InvalidOperationException)
                {
                    // The name is still in use: the scripts are not right yet.
                }
            }
        }

        return (expected, generated.ToImmutable());

        // Only names made from the one that changes: all the others are wrong because a place should not have changed.
        bool IsNamedAfter(Model model, ElementId id) => model.TopLevelOf(id).Equals(_renamed)
            || model.Dependencies.DependenciesOf(id).Any(dependency => dependency.Kind == DependencyKind.Automatic && model.TopLevelOf(dependency.DependsOn).Equals(_renamed));

        // By statement, in the order of the script, which no edit changes.
        IEnumerable<((string Kind, Place Statement) Key, ElementId Id)> Generated(Model model, Model other, Func<string, string> getText, Func<string, IEnumerable<TextEdit>> done) =>
            model.Elements.SelectMany(element => element.SelfAndDescendants())
                .Where(element => element is { Provider: null, Origin: not null } && other.Find(element.Id) is null && !IsNamed(element, getText))
                .OrderBy(element => element.Origin!.Span.Start).ThenBy(element => element.Id)
                .Select(element => ((element.Id.Kind, StatementAt(element.Origin!.Path, ToOriginal(done(element.Origin.Path), element.Origin.Span.Start))), element.Id));
    }

    private Evaluation Score(CompilationResult result, Model current, Model expected, ImmutableArray<(ElementId From, ElementId To)> generated, Func<string, IEnumerable<TextEdit>> edits)
    {
        var scores = new Dictionary<Place, long>();
        List<((string Kind, Place Statement, int Number) Key, ElementId Id)> created = [];
        List<((string Kind, Place Statement, int Number) Key, ElementId Id)> dropped = [];
        foreach (var error in result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            Add(error.Location, isEdited: true, ErrorWeight);
        }

        var comparison = ModelComparer.Compare(_kinds, current, expected, isTargetDatabase: true);
        foreach (var difference in comparison.Differences)
        {
            Visit(difference.Difference);
        }

        // The same text can mean another function with the same name.
        var used = UsesOf(current).ToHashSet();
        used.SymmetricExceptWith(UsesOf(expected));
        foreach (var (user, _) in used)
        {
            Add(current.Find(user)?.Origin, isEdited: true, weight: 1);
        }

        // An element with a wrong name is there twice. A name can have several parts to correct.
        foreach (var name in created.Join(dropped, item => item.Key, item => item.Key, (item, other) => (item.Key.Statement, Same: item.Id.Name.Parts.Zip(other.Id.Name.Parts).Count(pair => pair.First == pair.Second))))
        {
            scores[name.Statement] -= name.Same * (MissingWeight / 10);
        }

        foreach (var item in comparison.Unverifiable)
        {
            Add(current.Find(item.Element)?.Origin, isEdited: true, Distance(item.Property));
        }

        return new(scores, generated);

        // Only for the names that the rename takes and gives: nothing else can change what a call means.
        IEnumerable<(ElementId User, ElementId Used)> UsesOf(Model model) => _changes.SelectMany(change => new[] { change.From, change.To }).Where(id => id.Signature is not null)
            .Select(id => (_kinds.Get(id.Kind).NameScope, id.Name)).Distinct().SelectMany(name => new SymbolTable(_kinds, model.Elements).Find(name.NameScope, name.Name))
            .SelectMany(id => model.Dependencies.DependentsOf(id).Select(dependency => (dependency.Dependent, id)));

        void Visit(Difference difference)
        {
            if (difference.Kind != DifferenceKind.Alter)
            {
                var place = Add((difference.Source ?? difference.Target)!.Origin, isEdited: difference.Source is not null, MissingWeight);
                var list = difference.Source is null ? dropped : created;
                list.Add(((difference.Id.Kind, place, list.Count(item => item.Key.Kind == difference.Id.Kind && item.Key.Statement == place)), difference.Id));
                return;
            }

            foreach (var property in difference.Properties)
            {
                Add(difference.Source!.Origin, isEdited: true, Distance(property));
            }

            foreach (var child in difference.Children)
            {
                Visit(child);
            }
        }

        Place Add(SourceLocation? location, bool isEdited, long weight)
        {
            var place = location is null || !_scripts.ContainsKey(location.Path) ? Place.Nowhere : StatementAt(location.Path, isEdited ? ToOriginal(edits(location.Path), location.Span.Start) : location.Span.Start);
            scores[place] = scores.GetValueOrDefault(place) + weight;
            return place;
        }
    }

    /// <summary>The place in the original text of a place in the edited one.</summary>
    private static int ToOriginal(IEnumerable<TextEdit> edits, int offset)
    {
        var shift = 0;
        foreach (var edit in edits.OrderBy(edit => edit.Span))
        {
            var start = edit.Span.Start + shift;
            if (start >= offset)
            {
                break;
            }

            if (offset < start + edit.NewText.Length)
            {
                return edit.Span.Start;
            }

            shift += edit.NewText.Length - edit.Span.Length;
        }

        return offset - shift;
    }

    /// <summary>How many words are not the same. Each place that becomes right makes it smaller.</summary>
    private long Distance(PropertyDifference property)
    {
        var (left, right) = (Words(property.Source), Words(property.Target));
        if (left.SequenceEqual(right))
        {
            return 0;
        }

        var start = left.Zip(right).TakeWhile(pair => pair.First == pair.Second).Count();
        var end = left.Skip(start).Reverse().Zip(right.Skip(start).Reverse()).TakeWhile(pair => pair.First == pair.Second).Count();
        var (first, second) = (left[start..^end], right[start..^end]);
        if ((long)first.Count * second.Count > 4_000_000)
        {
            return 1 + first.Count + second.Count;
        }

        // The words to remove and to add, with the longest list of words that both have in the same order.
        var common = new int[second.Count + 1];
        foreach (var word in first)
        {
            var diagonal = 0;
            for (var index = 1; index <= second.Count; index++)
            {
                (diagonal, common[index]) = (common[index], word == second[index - 1] ? diagonal + 1 : Math.Max(common[index], common[index - 1]));
            }
        }

        return Math.Max(1, first.Count + second.Count - (2 * common[^1]));

        List<string> Words(PropertyValue? value) => value switch
        {
            null => [],
            PropertyValue.List list => [.. list.Items.SelectMany(Words)],
            PropertyValue.Map map => [.. map.Entries.SelectMany(entry => Words(entry.Value).Prepend(entry.Key))],
            _ => PostgresSqlParser.Instance.Scan(SourceText.From(value.ToString()!)) is var tokens ? [.. Enumerable.Range(0, tokens.Count).Select(index => _changes.Aggregate(tokens.TextOf(index).ToString(), (word, change) => change.Follow(word)))] : [],
        };
    }

    /// <summary>Adds what a generated name changes, also in the statements where nothing else does.</summary>
    private void AddCandidates(NameChange change, ElementId generated)
    {
        if (_changes.Contains(change))
        {
            return;
        }

        var model = _original.GetResult(_cancellationToken).Model;
        HashSet<Place> added = [.. model.Dependencies.DependentsOf(generated).Select(dependency => model.Find(dependency.Dependent) ?? model.Find(model.TopLevelOf(dependency.Dependent)))
            .OfType<Element>().Where(element => element is { Origin: not null, Provider: null }).Select(element => StatementAt(element.Origin!.Path, element.Origin.Span.Start)).Where(place => !Relevant.Contains(place))];
        Relevant.UnionWith(added);
        foreach (var known in _changes)
        {
            AddCandidates(known, added);
        }

        AddCandidates(change);
    }

    private void AddCandidates(NameChange change)
    {
        if (_changes.Add(change))
        {
            AddCandidates(change, Relevant);
        }
    }

    private void AddCandidates(NameChange change, IEnumerable<Place> places)
    {
        foreach (var group in places.GroupBy(place => place.Path))
        {
            var script = _scripts[group.Key];
            foreach (var place in group)
            {
                var statement = script.Statements[place.Index];
                AddCandidates(change, place, script.Tokens, statement.Span, body: null);

                // The body of a function is a text for the parser.
                var body = RoutineText.Find(statement);
                if (body is { IsExact: true, Language: "sql" })
                {
                    AddCandidates(change, place, PostgresSqlParser.Instance.Scan(SourceText.From(body.Content)), new(0, body.Content.Length), body);
                }
                else if (body is { IsExact: true, Language: "plpgsql" })
                {
                    // PostgreSQL only looks at the types of the variables: a wrong one is an error, and all the rest is for the user.
                    if (!_declaredTypes.TryGetValue(place, out var types))
                    {
                        _declaredTypes.Add(place, types = [.. PostgresSqlParser.Instance.ParsePlpgsql(statement).Variables.SelectMany(variable => variable.Collation is null ? [variable.BodySpan] : new[] { variable.BodySpan, variable.CollationSpan })]);
                    }

                    foreach (var type in types)
                    {
                        AddCandidates(change, place, PostgresSqlParser.Instance.Scan(SourceText.From(body.Content)), type, body);
                    }
                }
            }
        }
    }

    private void AddCandidates(NameChange change, Place statement, TokenList tokens, TextSpan span, RoutineText? body)
    {
        for (var index = tokens.IndexAt(span.Start); index < tokens.Count && tokens[index].Span.Start < span.End; index++)
        {
            if (change.Find(tokens, index) is { } found)
            {
                // Two changes can be about one word. The first one is what was asked.
                var place = body?.ToScript(found.Span) ?? found.Span;
                _candidates.TryAdd(new(statement.Path, place.Start), new(statement, new(statement.Path, place, body?.Escape(found.NewText) ?? found.NewText), found.IsLikely));
            }
        }
    }

    private Place StatementAt(string path, int offset)
    {
        var statements = _scripts[path].Statements;
        var index = 0;
        while (index < statements.Count && statements[index].Span.End < offset)
        {
            index++;
        }

        return new(path, Math.Min(index, statements.Count - 1));
    }

    /// <summary>The comments, the texts and the scripts that nothing compiles, where the old name still is.</summary>
    private IEnumerable<Diagnostic> FindTexts(ElementId from, ImmutableArray<TextEdit> edits, IEnumerable<KeyValuePair<string, SourceText>> otherScripts)
    {
        var name = WordOf(from.Name.Name);

        // Many things can be called id: then only where the name of the table is too, in the text or in its statement.
        var owner = from.Name.Parts.Length > 2 ? WordOf(from.Name.Parts[^2]) : null;
        var isPart = _kinds.FindPart(from.Kind) is not null;

        // The functions of the triggers of a table only say NEW and OLD.
        var row = owner is null ? null : new Regex($"""(?<![\w$])(?:NEW|OLD)\s*\)?\s*\.\s*"?{Regex.Escape(from.Name.Name)}(?![\w$])""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        var model = _original.GetResult(_cancellationToken).Model;
        var usedByTable = model.Find(model.TopLevelOf(from))?.SelfAndDescendants().SelectMany(part => model.Dependencies.DependenciesOf(part.Id)).Select(dependency => model.Find(dependency.DependsOn))
            .OfType<Element>().Where(element => element is { Origin: not null, Provider: null }).Select(element => StatementAt(element.Origin!.Path, element.Origin.Span.Start)).ToHashSet() ?? [];
        var done = edits.Select(edit => (edit.Path, edit.Span)).ToHashSet();
        foreach (var (path, script) in _scripts)
        {
            for (var index = 0; index < script.Tokens.Count; index++)
            {
                var token = script.Tokens[index];
                if (token.Kind is SqlTokenKind.Comment or SqlTokenKind.StringLiteral && !done.Contains((path, token.Span)))
                {
                    // A value of an enumeration alone in a text is probably this value.
                    var isLabel = isPart && token.Kind == SqlTokenKind.StringLiteral && script.Tokens.TextOf(index).Equals(SqlLiteral.Quote(from.Name.Name), StringComparison.Ordinal);
                    foreach (var diagnostic in FindIn(path, script.Source, token.Span, isLabel ? null : StatementAround(path, token.Span)))
                    {
                        yield return diagnostic;
                    }
                }
            }
        }

        foreach (var (path, text) in otherScripts)
        {
            foreach (var diagnostic in FindIn(path, text, new(0, text.Length), new(0, text.Length)))
            {
                yield return diagnostic;
            }
        }

        // With the comments before it.
        TextSpan StatementAround(string path, TextSpan span)
        {
            if (StatementAt(path, span.Start) is not { Index: >= 0 and var index })
            {
                return span;
            }

            var statement = _scripts[path].Statements[index].Span;
            return TextSpan.FromBounds(Math.Min(span.Start, statement.Start), Math.Max(span.End, statement.End));
        }

        IEnumerable<Diagnostic> FindIn(string path, SourceText text, TextSpan span, TextSpan? around)
        {
            var part = text.GetText(span);
            return around is { } context && owner?.IsMatch(text.GetText(context)) == false && !IsRow(path, text.GetText(context), context.Start) ? []
                : name.Matches(part).Select(match => new TextSpan(span.Start + match.Index, match.Length)).Where(match => !done.Contains((path, match)))
                    .Select(match => new Diagnostic(ToReview, SourceLocation.Create(path, text, match), RefactoringMessages.PGDT3018(from)));
        }

        bool IsRow(string path, string text, int start) => row?.IsMatch(text) == true && _scripts.ContainsKey(path) && usedByTable.Contains(StatementAt(path, start));

        static Regex WordOf(string name) => new($@"(?<![\w$]){Regex.Escape(name)}(?![\w$])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
    }

    /// <summary>A statement, or a character, of a file.</summary>
    private readonly record struct Place(string Path, int Index)
    {
        public static Place Nowhere { get; } = new("", -1);
    }

    /// <summary>A place that can have to change.</summary>
    private sealed class Candidate(Place statement, TextEdit edit, bool isLikely)
    {
        public Place Statement { get; } = statement;

        public TextEdit Edit { get; } = edit;

        /// <summary>Whether to try with it first.</summary>
        public bool IsLikely { get; } = isLikely;

        public bool IsOn { get; set; } = isLikely;
    }

    /// <summary>What a try gives. Zero is right.</summary>
    private sealed record Evaluation(Dictionary<Place, long> Scores, ImmutableArray<(ElementId From, ElementId To)> Generated)
    {
        public long Total { get; } = Scores.Values.Sum();
    }
}
