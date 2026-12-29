using System.Collections.Immutable;
using PGDT.Core.Modeling;

namespace PGDT.Core.Kinds;

/// <summary>For a kind whose elements can get another name, or go to another schema, and keep what they hold.</summary>
/// <remarks>
/// The operations run before every other change, one after the other, in the order of the Refactorlog (ADR 0016). They
/// must do no more than what <see cref="ModelRenamer"/> does to a Model.
/// </remarks>
public interface IElementRenamer : IElementPart
{
    /// <summary>
    /// Whether the names of other elements start with the name of these, although they are not parts of them: a schema.
    /// </summary>
    bool IsNamespace => false;

    /// <summary>Whether PostgreSQL takes an element to the new schema of what it belongs to: the sequence of a column.</summary>
    bool FollowsOwner => false;

    /// <summary>Whether an element can go to another schema by itself.</summary>
    /// <param name="element">The element as it is before.</param>
    bool CanMove(Element element) => false;

    /// <summary>
    /// Whether nobody chose the name: PostgreSQL made it from the one of what owns the element, such as the column of a
    /// sequence. With another name in the Target, it is then the same element.
    /// </summary>
    /// <param name="element">The element.</param>
    bool HasGeneratedName(Element element) => false;

    /// <summary>Gives another name.</summary>
    /// <param name="element">The element as it is just before.</param>
    /// <param name="newId">Its new id, in the same place.</param>
    IEnumerable<Operation> Rename(Element element, ElementId newId);

    /// <summary>Takes an element to another schema. Only called when <see cref="CanMove"/> says so.</summary>
    /// <param name="element">The element as it is just before.</param>
    /// <param name="newId">Its new id, with the same name.</param>
    IEnumerable<Operation> Move(Element element, ElementId newId) => throw new NotSupportedException($"{GetType().Name} cannot move an element.");

    /// <summary>
    /// Keeps the names that PostgreSQL made from the old one, and that it does not change. Also called when what contains
    /// the element gets another name.
    /// </summary>
    /// <param name="renamed">The element with its new name.</param>
    /// <param name="before">The element before.</param>
    void KeepNames(ElementBuilder renamed, Element before)
    {
    }
}

/// <summary>
/// For a kind with parts that have a name but are not elements, such as the values of an enumeration. In a Refactorlog
/// they have an id of their own, whose name starts with the one of the element.
/// </summary>
public interface IPartRenamer : IElementPart
{
    /// <summary>What an id of a part has as its kind. Stable, and not the id of an element kind.</summary>
    string PartKind { get; }

    /// <summary>The names of the parts of an element.</summary>
    ImmutableArray<string> GetPartNames(Element element);

    /// <summary>Gives another name to a part of a database.</summary>
    Operation RenamePart(Element element, string oldName, string newName);

    /// <summary>Gives another name to a part of a Model.</summary>
    void RenamePart(ElementBuilder element, string oldName, string newName);
}

/// <summary>
/// For a part whose properties have names inside a text, such as an expression or a type. References
/// (<see cref="PropertyValue.Reference"/>) need nothing.
/// </summary>
public interface INameRewriter : IElementPart
{
    /// <summary>Writes the new names.</summary>
    /// <param name="element">The element, which can already have a new name itself.</param>
    /// <param name="before">The element before.</param>
    /// <param name="names">What has another name.</param>
    void RewriteNames(ElementBuilder element, Element before, RenamedNames names);

    /// <summary>
    /// Replaces the texts that PostgreSQL keeps as they are after a rename, such as the body of a function, by what they
    /// mean: names that <see cref="RewriteNames"/> finds. To change a project, one compares two of its versions this way.
    /// </summary>
    /// <param name="element">An element of a project.</param>
    void ReadTexts(ElementBuilder element)
    {
    }
}

/// <summary>Everything that has another name after one rename. Immutable.</summary>
public sealed class RenamedNames
{
    private readonly Dictionary<ElementId, ElementId> _ids;
    private readonly Dictionary<(string Scope, QualifiedName Name), QualifiedName> _names;
    private readonly (string From, string To)? _namespace;
    private readonly HashSet<string> _parts;

    internal RenamedNames(
        ElementId from, ElementId to, Dictionary<ElementId, ElementId> ids, Dictionary<(string Scope, QualifiedName Name), QualifiedName> names, (string From, string To)? space)
    {
        (From, To, _ids, _names, _namespace) = (from, to, ids, names, space);
        _parts = [.. names.SelectMany(pair => pair.Key.Name.Parts.Zip(pair.Value.Parts)).Append((from.Name.Name, to.Name.Name)).Append(space ?? ("", "")).Where(pair => pair.Item1 != pair.Item2).Select(pair => pair.Item1)];
    }

    /// <summary>What was renamed: an element, or a part (<see cref="IPartRenamer"/>).</summary>
    public ElementId From { get; }

    /// <summary>Its new id.</summary>
    public ElementId To { get; }

    /// <summary>Everything as it was before. A query only makes sense with the columns that it reads.</summary>
    public required Model Before { get; init; }

    /// <summary>The new id of an element, or the same one.</summary>
    public ElementId Find(ElementId id) => _ids.GetValueOrDefault(id, id);

    /// <summary>The new name of something, or the same one.</summary>
    /// <param name="scope">The set of names (<see cref="IElementKind.NameScope"/>).</param>
    /// <param name="name">The complete name.</param>
    public QualifiedName Find(string scope, QualifiedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _names.GetValueOrDefault((scope, name))
            ?? (_namespace is { } space && name.Parts.Length > 1 && name.Parts[0] == space.From ? new([space.To, .. name.Parts.Skip(1)]) : name);
    }

    /// <summary>Whether a text can have one of the old names. Reading it is only worth it then.</summary>
    public bool CanBeIn(string text) => _parts.Any(part => text.Contains(part, StringComparison.Ordinal) || part.Contains('"', StringComparison.Ordinal));

    internal PropertyValue Rewrite(PropertyValue value) => value switch
    {
        PropertyValue.Reference reference => Find(reference.Value) is var id && id.Equals(reference.Value) ? value : new PropertyValue.Reference(id),
        PropertyValue.List list => new PropertyValue.List([.. list.Items.Select(Rewrite)]),
        PropertyValue.Map map => new PropertyValue.Map(map.Entries.Select(entry => KeyValuePair.Create(entry.Key, Rewrite(entry.Value)))),
        _ => value,
    };
}
