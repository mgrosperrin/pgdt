using System.Collections.Immutable;
using PGDT.Core.Modeling;

namespace PGDT.Core.Kinds;

/// <summary>
/// Does to a Model what PostgreSQL does to a database when something gets another name: everything that uses it follows,
/// because PostgreSQL knows objects by number and not by name.
/// </summary>
public static class ModelRenamer
{
    /// <summary>Renames or moves one element, or one part (<see cref="IPartRenamer"/>).</summary>
    /// <param name="kinds">The kinds of the Model.</param>
    /// <param name="model">The Model.</param>
    /// <param name="from">What it is called.</param>
    /// <param name="to">What it will be called: another name, or another schema.</param>
    /// <param name="newIds">The elements that have another id, from the old one to the new one.</param>
    /// <exception cref="ArgumentException">Nothing has the old id.</exception>
    /// <exception cref="InvalidOperationException">Something else has the new id.</exception>
    public static Model Rename(ElementKindRegistry kinds, Model model, ElementId from, ElementId to, out IReadOnlyDictionary<ElementId, ElementId> newIds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (kinds.FindPart(from.Kind) is { } part)
        {
            return RenamePart(kinds, model, part, from, to, out newIds);
        }

        // What contains the names is in several places: ids, other names that elements take, and texts.
        var ids = FindNewIds(kinds, model, from, to);
        FollowSignatures(kinds, model, from, to, ids);
        newIds = ids;
        if (ids.Values.FirstOrDefault(id => !ids.ContainsKey(id) && model.Find(id) is not null) is { } taken)
        {
            throw new InvalidOperationException($"The Model already has {taken}.");
        }

        return Rewrite(kinds, model, NamesFor(kinds, model, from, to, ids));
    }

    /// <summary>A Model where the texts are what they mean (<see cref="INameRewriter.ReadTexts"/>).</summary>
    /// <param name="kinds">The kinds of the Model.</param>
    /// <param name="model">The Model of a project.</param>
    public static Model ReadTexts(ElementKindRegistry kinds, Model model)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(model);
        return Model.Create(model.Elements.Select(Read), model.Dependencies.Dependencies);

        Element Read(Element element)
        {
            var result = element.ToBuilder();
            foreach (var part in kinds.PartsOf(element.Id.Kind).OfType<INameRewriter>())
            {
                part.ReadTexts(result);
            }

            return result.Build() is var built && built.Equals(element) ? element : built;
        }
    }

    private static RenamedNames NamesFor(ElementKindRegistry kinds, Model model, ElementId from, ElementId to, Dictionary<ElementId, ElementId> ids)
    {
        var moved = ids.Keys.Select(model.Find).OfType<Element>().ToDictionary(element => element.Id, element => Move(kinds, element, ids));
        var names = new Dictionary<(string, QualifiedName), QualifiedName>();
        foreach (var (id, after) in moved)
        {
            var kind = kinds.Get(id.Kind);
            names.TryAdd((kind.NameScope, id.Name), after.Id.Name);
            foreach (var (old, @new) in kind.GetOtherNames(model.Find(id)!).Zip(kind.GetOtherNames(after)))
            {
                names.TryAdd((old.Scope, old.Name), @new.Name);
            }
        }

        return new(from, to, ids, names, kinds.FindRenamer(from.Kind)?.IsNamespace == true ? (from.Name.Name, to.Name.Name) : null) { Before = model };
    }

    /// <summary>The id of a function has the types of its arguments.</summary>
    private static void FollowSignatures(ElementKindRegistry kinds, Model model, ElementId from, ElementId to, Dictionary<ElementId, ElementId> ids)
    {
        RenamedNames? names = null;
        foreach (var id in model.Elements.Select(element => element.Id).Where(id => id.Signature is { Length: > 0 } && kinds.Get(id.Kind) is ISignatureResolver))
        {
            names ??= NamesFor(kinds, model, from, to, ids);
            if (((ISignatureResolver)kinds.Get(id.Kind)).RenameInSignature(id.Signature!, names) is var signature && signature != id.Signature)
            {
                ids[id] = new(id.Kind, ids.GetValueOrDefault(id, id).Name, signature);
            }
        }
    }

    /// <summary>
    /// What has one of the names that a rename gives, in any set of names: no table can have the name of an index.
    /// PostgreSQL would refuse the rename.
    /// </summary>
    /// <param name="kinds">The kinds of the Model.</param>
    /// <param name="model">The Model.</param>
    /// <param name="from">What it is called.</param>
    /// <param name="to">What it would be called.</param>
    /// <returns><see langword="null"/> when all the names are free.</returns>
    /// <exception cref="ArgumentException">Nothing has the old id.</exception>
    public static ElementId? FindTaken(ElementKindRegistry kinds, Model model, ElementId from, ElementId to)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (kinds.FindPart(from.Kind) is { } part)
        {
            return kinds.OwnerOf(from) is { } owner && model.TryFind(owner, out var element) && part.GetPartNames(element).Contains(to.Name.Name) ? to : null;
        }

        // An index has the id of its table in its own, and keeps its name: the table cannot take it.
        var ids = FindNewIds(kinds, model, from, to);
        var wanted = new Dictionary<(string, QualifiedName, string?), ElementId>();
        foreach (var element in ids.Keys.Select(model.Find).OfType<Element>())
        {
            foreach (var name in NamesOf(kinds, Move(kinds, element, ids)))
            {
                if (!wanted.TryAdd(name, element.Id) && !wanted[name].Equals(element.Id))
                {
                    return element.Id.Equals(from) ? wanted[name] : element.Id;
                }
            }
        }

        return model.Elements.SelectMany(element => element.SelfAndDescendants())
            .FirstOrDefault(element => !ids.ContainsKey(element.Id) && NamesOf(kinds, element).Any(wanted.ContainsKey))?.Id;
    }

    /// <summary>What has one of the ids that a rename gives, so that <see cref="Rename"/> is not possible yet.</summary>
    /// <param name="kinds">The kinds of the Model.</param>
    /// <param name="model">The Model.</param>
    /// <param name="from">What it is called.</param>
    /// <param name="to">What it would be called.</param>
    /// <returns><see langword="null"/> when all the ids are free.</returns>
    /// <exception cref="ArgumentException">Nothing has the old id.</exception>
    public static ElementId? FindSame(ElementKindRegistry kinds, Model model, ElementId from, ElementId to)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(model);
        if (kinds.FindPart(from.Kind) is not null)
        {
            return null;
        }

        var ids = FindNewIds(kinds, model, from, to);
        return ids.Values.FirstOrDefault(id => !ids.ContainsKey(id) && model.Find(id) is not null);
    }

    /// <summary>
    /// The names that nothing else can have while an element has them, with the set of each one. Two functions can share a
    /// name when their arguments differ.
    /// </summary>
    public static IEnumerable<(string Scope, QualifiedName Name, string? Signature)> NamesOf(ElementKindRegistry kinds, Element element)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(element);
        var kind = kinds.Get(element.Id.Kind);
        return kind.GetOtherNames(element).Where(name => name.IsExclusive).Select(name => (name.Scope, name.Name, (string?)null)).Prepend((kind.NameScope, element.Id.Name, element.Id.Signature)).Distinct();
    }

    /// <summary>The ids that change: with the element, its parts, and what goes to another schema with it.</summary>
    private static Dictionary<ElementId, ElementId> FindNewIds(ElementKindRegistry kinds, Model model, ElementId from, ElementId to)
    {
        if (!model.TryFind(from, out var renamed))
        {
            throw new ArgumentException($"The Model does not have {from}.", nameof(from));
        }

        var ids = new Dictionary<ElementId, ElementId>();
        Follow(renamed, to);
        if (from.Name.Name != to.Name.Name)
        {
            FollowImplied(from);
        }

        if (kinds.FindRenamer(from.Kind)?.IsNamespace == true)
        {
            foreach (var element in model.Elements.Where(element => element.Id.Name.Parts is [var schema, _, ..] && schema == from.Name.Name))
            {
                Follow(element, new(element.Id.Kind, new([to.Name.Name, .. element.Id.Name.Parts.Skip(1)]), element.Id.Signature));
            }
        }
        else if (from.Name.Parts.Length == 2 && from.Name.Parts[0] != to.Name.Parts[0])
        {
            FollowOwned(renamed);
        }

        return ids;

        void Follow(Element element, ElementId id)
        {
            ids[element.Id] = id;
            foreach (var child in element.Children)
            {
                Follow(child, child.Id.Rebase(element.Id, id));
            }
        }

        // The column of a partition has the name of the one that it comes from.
        void FollowImplied(ElementId origin)
        {
            foreach (var id in model.Dependencies.DependentsOf(origin).Select(dependency => dependency.Dependent).Distinct())
            {
                if (model.ParentOf(id) is not null && origin.Equals(model.Find(id)!.ImpliedBy) && !ids.ContainsKey(id))
                {
                    Follow(model.Find(id)!, new(id.Kind, id.Name.Qualifier!.Append(to.Name.Name), id.Signature));
                    FollowImplied(id);
                }
            }
        }

        // The sequences of a table go to its new schema with it. Its partitions and its extended statistics do not.
        void FollowOwned(Element owner)
        {
            foreach (var id in owner.SelfAndDescendants().SelectMany(element => model.Dependencies.DependentsOf(element.Id))
                .Where(dependency => dependency.Kind == DependencyKind.Automatic).Select(dependency => dependency.Dependent))
            {
                if (model.Find(id) is { } found && model.ParentOf(id) is null && kinds.FindRenamer(id.Kind)?.FollowsOwner == true && !ids.ContainsKey(id) && id.Name.Parts.Length == 2 && id.Name.Parts[0] == from.Name.Parts[0])
                {
                    Follow(found, new(id.Kind, new(to.Name.Parts[0], id.Name.Name), id.Signature));
                }
            }
        }
    }

    private static Model RenamePart(ElementKindRegistry kinds, Model model, IPartRenamer part, ElementId from, ElementId to, out IReadOnlyDictionary<ElementId, ElementId> newIds)
    {
        newIds = ImmutableDictionary<ElementId, ElementId>.Empty;
        var id = kinds.OwnerOf(from);
        if (id is null || !model.TryFind(id, out var owner) || !part.GetPartNames(owner).Contains(from.Name.Name))
        {
            throw new ArgumentException($"The Model does not have {from}.", nameof(from));
        }

        if (part.GetPartNames(owner).Contains(to.Name.Name))
        {
            throw new InvalidOperationException($"The Model already has {to}.");
        }

        var names = new RenamedNames(from, to, new() { [from] = to }, [], null) { Before = model };
        var builder = model.ToBuilder();
        part.RenamePart(Descend(builder.Element(model.TopLevelOf(id)), id), from.Name.Name, to.Name.Name);
        return Rewrite(kinds, builder.Build(), names);

        static ElementBuilder Descend(ElementBuilder element, ElementId id) => element.Id.Equals(id) ? element
            : Descend(element.Children.First(child => id.Name.Parts.Take(child.Id.Name.Parts.Length).SequenceEqual(child.Id.Name.Parts)), id);
    }

    /// <summary>An element and its parts, with their new ids and the names that PostgreSQL keeps.</summary>
    private static Element Move(ElementKindRegistry kinds, Element element, Dictionary<ElementId, ElementId> ids)
    {
        var result = element.ToBuilder().WithId(ids[element.Id]);
        Keep(result, element);
        return result.Build();

        void Keep(ElementBuilder renamed, Element before)
        {
            if (renamed.Id.Equals(before.Id))
            {
                return;
            }

            kinds.FindRenamer(before.Id.Kind)?.KeepNames(renamed, before);
            foreach (var child in before.Children)
            {
                Keep(renamed.Child(ids[child.Id]), child);
            }
        }
    }

    private static Model Rewrite(ElementKindRegistry kinds, Model model, RenamedNames names) => Model.Create(
        model.Elements.Select(element => Rewrite(kinds, element, names)),
        model.Dependencies.Dependencies.Select(dependency => dependency with { Dependent = names.Find(dependency.Dependent), DependsOn = names.Find(dependency.DependsOn) }));

    private static Element Rewrite(ElementKindRegistry kinds, Element element, RenamedNames names)
    {
        var id = names.Find(element.Id);
        var result = element.ToBuilder();
        if (!id.Equals(element.Id))
        {
            result = result.WithId(id);
        }

        Rewrite(result, element);
        return result.Build() is var built && built.Equals(element) ? element : built;

        void Rewrite(ElementBuilder after, Element before)
        {
            if (!after.Id.Equals(before.Id))
            {
                kinds.FindRenamer(before.Id.Kind)?.KeepNames(after, before);
            }

            foreach (var (name, value) in after.Values.ToList())
            {
                after.Values[name] = names.Rewrite(value);
            }

            after.ImpliedBy = after.ImpliedBy is { } origin ? names.Find(origin) : null;
            foreach (var part in kinds.PartsOf(before.Id.Kind).OfType<INameRewriter>())
            {
                part.RewriteNames(after, before, names);
            }

            // Renaming one child does not rename what contains it.
            foreach (var child in before.Children)
            {
                var newId = names.Find(child.Id);
                var current = child.Id.Rebase(before.Id, after.Id);
                if (!current.Equals(newId))
                {
                    var moved = after.Child(current).WithId(newId);
                    after.RemoveChild(current);
                    after.AddChild(moved);
                }

                Rewrite(after.Child(newId), child);
            }
        }
    }
}
