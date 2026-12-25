using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;

namespace PGDT.Core.Refactoring;

/// <summary>One thing of the Target that gets another name.</summary>
/// <param name="Kind">What happens.</param>
/// <param name="Element">The element just before, or the one that has the part.</param>
/// <param name="From">What it is called then.</param>
/// <param name="To">What it is called after.</param>
public sealed record RenameStep(RefactorOperationKind Kind, Element Element, ElementId From, ElementId To);

/// <summary>
/// What a deployment renames before everything else. The comparison and the planner then work with a Target where it is
/// done (ADR 0016). Immutable.
/// </summary>
public sealed class TargetRenames
{
    private readonly Dictionary<ElementId, ElementId> _oldIds = [];
    private readonly Dictionary<ElementId, ElementId> _renamed = [];

    private TargetRenames(Model before) => (Before, After, Steps) = (before, before, []);

    /// <summary>The database as it is.</summary>
    public Model Before { get; }

    /// <summary>The database once everything is renamed.</summary>
    public Model After { get; private set; }

    /// <summary>What to rename, in order.</summary>
    public ImmutableArray<RenameStep> Steps { get; private set; }

    /// <summary>Nothing to rename.</summary>
    public static TargetRenames None(Model target) => new(target);

    /// <summary>Renames one more thing.</summary>
    /// <remarks>To see the result, it can go to another schema with another name. A deployment needs two operations for that.</remarks>
    /// <exception cref="ArgumentException">Nothing has the old name.</exception>
    /// <exception cref="InvalidOperationException">Something else has the new name.</exception>
    public TargetRenames Then(ElementKindRegistry kinds, ElementId from, ElementId to)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var kind = RefactorOperation.KindOf(from, to) ?? RefactorOperationKind.MoveSchema;
        var model = ModelRenamer.Rename(kinds, After, from, to, out var newIds);
        var result = new TargetRenames(Before) { After = model, Steps = Steps.Add(new(kind, After.Find(kinds.OwnerOf(from) ?? from)!, from, to)) };
        foreach (var element in After.Elements.SelectMany(element => element.SelfAndDescendants()))
        {
            var id = newIds.GetValueOrDefault(element.Id, element.Id);
            if (ToDatabase(element.Id) is var old && !old.Equals(id))
            {
                result._oldIds.Add(id, old);
            }
        }

        foreach (var (id, old) in _renamed.Where(pair => !pair.Key.Equals(from)))
        {
            // What contains it can have another name now. A part is not an element.
            result._renamed[newIds.GetValueOrDefault(id) ?? (kinds.OwnerOf(id) is { } owner && newIds.GetValueOrDefault(owner) is { } moved ? id.Rebase(owner, moved) : id)] = old;
        }

        result._renamed[to] = _renamed.GetValueOrDefault(from) ?? ToDatabase(kinds, from);
        return result;
    }

    /// <summary>What an element is called in the database now.</summary>
    /// <param name="id">What it is called once everything is renamed.</param>
    public ElementId ToDatabase(ElementId id) => _oldIds.GetValueOrDefault(id, id);

    /// <summary>What something is called in the database now.</summary>
    /// <param name="kinds">The kinds of the Model.</param>
    /// <param name="id">What it is called once everything is renamed. It can be a part of an element.</param>
    public ElementId ToDatabase(ElementKindRegistry kinds, ElementId id)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(id);
        return _renamed.GetValueOrDefault(id) ?? (kinds.OwnerOf(id) is { } owner ? id.Rebase(owner, ToDatabase(owner)) : ToDatabase(id));
    }

    /// <summary>Everything that has another name itself, in the order of the steps: what the database calls it, and the new name.</summary>
    public IEnumerable<(ElementId Old, ElementId New)> Renamed => _renamed.Select(pair => (pair.Value, pair.Key));

    /// <summary>What something is called once everything is renamed.</summary>
    /// <param name="kinds">The kinds of the Model.</param>
    /// <param name="id">What it is called in the database now. It can be a part of an element.</param>
    public ElementId FromDatabase(ElementKindRegistry kinds, ElementId id)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(id);
        return _renamed.FirstOrDefault(pair => pair.Value.Equals(id)).Key
            ?? (kinds.OwnerOf(id) is { } owner ? id.Rebase(owner, FromDatabase(kinds, owner)) : _oldIds.FirstOrDefault(pair => pair.Value.Equals(id)).Key ?? id);
    }

    /// <summary>
    /// What an element is called in the database now when it has another name itself, and not only what contains it.
    /// </summary>
    public ElementId? FindOldName(ElementId id) => _renamed.GetValueOrDefault(id);

    /// <summary>The parts of an element that have another name, from the old id to the new one.</summary>
    public IEnumerable<(ElementId From, ElementId To)> PartsOf(ElementId element, ElementKindRegistry kinds) =>
        _renamed.Where(pair => element.Equals(kinds?.OwnerOf(pair.Key))).Select(pair => (pair.Value, pair.Key)).OrderBy(pair => pair.Key);
}
