using System.Collections.Immutable;
using System.Globalization;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Refactoring;

namespace PGDT.Comparison;

/// <summary>
/// Puts renames in an order that PostgreSQL accepts: a name is free before something else gets it, whatever the kinds of
/// both. The result is the same as the one of the renames that it gets, one simple operation at a time.
/// </summary>
/// <param name="kinds">The kinds of the Model.</param>
/// <param name="wanted">The renames in any order. All the names are different once they are done.</param>
internal sealed class RenameOrdering(ElementKindRegistry kinds, TargetRenames wanted)
{
    /// <summary>How a third name starts.</summary>
    public const string Aside = "pgdt_rename_";

    /// <summary>One thing with a new name of its own.</summary>
    /// <param name="Old">What the database calls it.</param>
    /// <param name="New">What it is called at the end.</param>
    private sealed record Goal(ElementId Old, ElementId New);

    private readonly List<Goal> _waiting = [];
    private TargetRenames _done = TargetRenames.None(wanted.Before);

    public TargetRenames Order()
    {
        _waiting.AddRange(wanted.Renamed.Where(item => !item.Old.Equals(item.New)).Select(item => new Goal(item.Old, item.New)));
        var isAside = new HashSet<ElementId>();
        while (_waiting.Count > 0)
        {
            var (goal, next) = _waiting.Select(goal => (goal, Next: FindNext(goal))).FirstOrDefault(item => item.Next is not null);
            if (goal is null)
            {
                // Things that exchange their names, such as a table and a sequence: one of them needs a third name.
                goal = _waiting.FirstOrDefault(item => !isAside.Contains(item.Old) && item.New.Name.Parts.Length > 1)
                    ?? throw new InvalidOperationException($"No order is possible for {string.Join(", ", _waiting)}.");
                isAside.Add(goal.Old);
                next = FindFreeName(kinds, _done.After, NameNow(goal.Old));
            }

            _done = _done.Then(kinds, NameNow(goal.Old), next!);
            if (Targets(goal).IsEmpty)
            {
                _waiting.Remove(goal);
            }
        }

        return _done;
    }

    private ElementId NameNow(ElementId old) => _done.FromDatabase(kinds, old);

    /// <summary>The next operation for something, or <see langword="null"/> when it has to wait.</summary>
    private ElementId? FindNext(Goal goal)
    {
        // What belongs to a table goes to the other schema with it.
        if (goal.Old.Name.Parts.Length == 2 && _waiting.Any(other => other != goal && MovesWith(goal, other)))
        {
            return null;
        }

        return Targets(goal).FirstOrDefault(to => ModelRenamer.FindTaken(kinds, _done.After, NameNow(goal.Old), to) is null);
    }

    private bool MovesWith(Goal goal, Goal owner) => owner.New.Name.Parts.Length == 2 && owner.Old.Name.Parts[0] == goal.Old.Name.Parts[0]
        && owner.New.Name.Parts[0] != SchemaAtTheEnd(owner.Old.Name.Parts[0])
        && wanted.Before.Dependencies.DependenciesOf(goal.Old).Any(dependency => dependency.Kind == DependencyKind.Automatic && wanted.Before.TopLevelOf(dependency.DependsOn).Equals(owner.Old));

    /// <summary>What one operation can do for something, or nothing when it has its name.</summary>
    private ImmutableArray<ElementId> Targets(Goal goal)
    {
        var now = NameNow(goal.Old);
        var last = goal.New.Name.Name;
        if (now.Name.Parts.Length != 2)
        {
            return now.Name.Name == last ? [] : [WithName(now, last)];
        }

        // The schema can wait for its new name too.
        var schema = SchemaNow(goal.New.Name.Parts[0]);
        var isRenamed = now.Name.Name != last;
        var isMoved = now.Name.Parts[0] != schema;
        return
        [
            .. isMoved ? [new(now.Kind, new(schema, now.Name.Name), now.Signature)] : ImmutableArray<ElementId>.Empty,
            .. isRenamed ? [WithName(now, last)] : ImmutableArray<ElementId>.Empty,
        ];
    }

    private string SchemaNow(string atTheEnd) => _waiting.Find(goal => goal.New.Name.Parts is [var name] && name == atTheEnd && IsNamespace(goal.New)) is { } schema
        ? NameNow(schema.Old).Name.Name : atTheEnd;

    private string SchemaAtTheEnd(string old) => _waiting.Find(goal => goal.Old.Name.Parts is [var name] && name == old && IsNamespace(goal.Old))?.New.Name.Name ?? old;

    private bool IsNamespace(ElementId id) => kinds.FindRenamer(id.Kind)?.IsNamespace == true;

    /// <summary>A name that nothing has, for a moment.</summary>
    public static ElementId FindFreeName(ElementKindRegistry kinds, Model model, ElementId now) => Enumerable.Range(1, int.MaxValue)
        .Select(number => WithName(now, string.Create(CultureInfo.InvariantCulture, $"{Aside}{number}"))).First(name => ModelRenamer.FindTaken(kinds, model, now, name) is null);

    private static ElementId WithName(ElementId id, string name) => new(id.Kind, new([.. id.Name.Parts[..^1], name]), id.Signature);
}
