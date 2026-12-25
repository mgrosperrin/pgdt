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

        if (!model.TryFind(from, out var renamed))
        {
            throw new ArgumentException($"The Model does not have {from}.", nameof(from));
        }

        // What contains the names is in several places: ids, other names that elements take, and texts.
        var ids = new Dictionary<ElementId, ElementId>();
        var isNamespace = kinds.FindRenamer(from.Kind)?.IsNamespace == true;
        Follow(renamed, to);
        if (isNamespace)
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

        newIds = ids;
        if (ids.Values.FirstOrDefault(id => !ids.ContainsKey(id) && model.Find(id) is not null) is { } taken)
        {
            throw new InvalidOperationException($"The Model already has {taken}.");
        }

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

        return Rewrite(kinds, model, new(from, to, ids, names, isNamespace ? (from.Name.Name, to.Name.Name) : null));

        void Follow(Element element, ElementId id)
        {
            ids[element.Id] = id;
            foreach (var child in element.Children)
            {
                Follow(child, child.Id.Rebase(element.Id, id));
            }
        }

        // The sequences of a table go to its new schema with it.
        void FollowOwned(Element owner)
        {
            foreach (var id in owner.SelfAndDescendants().SelectMany(element => model.Dependencies.DependentsOf(element.Id))
                .Where(dependency => dependency.Kind == DependencyKind.Automatic).Select(dependency => dependency.Dependent))
            {
                if (model.Find(id) is { } found && model.ParentOf(id) is null && !ids.ContainsKey(id) && id.Name.Parts.Length == 2 && id.Name.Parts[0] == from.Name.Parts[0])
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

        var names = new RenamedNames(from, to, new() { [from] = to }, [], null);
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
