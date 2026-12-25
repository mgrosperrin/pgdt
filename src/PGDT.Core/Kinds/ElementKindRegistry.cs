using System.Collections.Immutable;
using System.Reflection;
using PGDT.Core.Modeling;
using PGDT.Parsing;

namespace PGDT.Core.Kinds;

/// <summary>The element kinds and facets of some assemblies, found by scanning them.</summary>
public sealed class ElementKindRegistry
{
    private readonly Dictionary<string, IElementKind> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ImmutableArray<IElementPart>> _parts = new(StringComparer.Ordinal);
    private readonly Dictionary<StatementShape, IStatementBinder> _binders = [];

    /// <summary>Creates every class of the assemblies that implements <see cref="IElementPart"/>.</summary>
    /// <exception cref="InvalidOperationException">The kinds are not consistent with each other.</exception>
    public ElementKindRegistry(IEnumerable<Assembly> assemblies)
        : this(assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IElementPart)))
            .Select(type => (IElementPart)Activator.CreateInstance(type, nonPublic: true)!))
    {
    }

    /// <summary>Creates a registry of given kinds and facets, for tests.</summary>
    /// <exception cref="InvalidOperationException">The kinds are not consistent with each other.</exception>
    public ElementKindRegistry(IEnumerable<IElementPart> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var all = parts.ToArray();
        foreach (var kind in all.OfType<IElementKind>())
        {
            Check(ElementId.IsKindId(kind.Id), $"{kind.GetType().Name} has an invalid id: {kind.Id}");
            Check(ElementId.IsKindId(kind.NameScope), $"{kind.Id} has an invalid name scope: {kind.NameScope}");
            Check(_byId.TryAdd(kind.Id, kind), $"Two element kinds have the id {kind.Id}.");
        }

        foreach (var binder in all.OfType<IStatementBinder>())
        {
            foreach (var statement in binder.Statements)
            {
                Check(_binders.TryAdd(statement, binder), $"Two element kinds bind {statement}.");
            }
        }

        // Parents first, so that a reader finds the parent of what it reads.
        Kinds = [.. _byId.Values.OrderBy(kind => Depth(kind, [])).ThenBy(kind => kind.Id, StringComparer.Ordinal)];
        Facets = [.. all.OfType<IElementFacet>().OrderBy(facet => facet.GetType().FullName, StringComparer.Ordinal)];
        foreach (var kind in Kinds)
        {
            ImmutableArray<IElementPart> kindParts = [kind, .. Facets.Where(facet => facet.AppliesTo(kind))];
            var names = kindParts.SelectMany(part => part.Properties).Append(ElementProperty.Comment).Select(property => property.Name).ToArray();
            Check(names.Distinct().Count() == names.Length, $"The element kind {kind.Id} has two properties of the same name.");
            _parts.Add(kind.Id, kindParts);
        }

        int Depth(IElementKind kind, ImmutableHashSet<string> below)
        {
            Check(!below.Contains(kind.Id), $"The element kind {kind.Id} contains itself.");
            var depth = 0;
            foreach (var parent in kind.ParentKinds)
            {
                Check(_byId.ContainsKey(parent), $"The element kind {kind.Id} is in the unknown kind {parent}.");
                depth = Math.Max(depth, Depth(_byId[parent], below.Add(kind.Id)) + 1);
            }

            return depth;
        }

        static void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
    }

    /// <summary>All kinds; a kind comes after those that contain it.</summary>
    public ImmutableArray<IElementKind> Kinds { get; }

    /// <summary>All facets.</summary>
    public ImmutableArray<IElementFacet> Facets { get; }

    /// <summary>Whether there is a kind with an id.</summary>
    public bool Contains(string id) => _byId.ContainsKey(id);

    /// <summary>The kind with an id.</summary>
    /// <exception cref="KeyNotFoundException">There is none.</exception>
    public IElementKind Get(string id) => _byId.TryGetValue(id, out var kind)
        ? kind
        : throw new KeyNotFoundException($"Unknown element kind: {id}");

    /// <summary>A kind, then the facets that apply to it.</summary>
    /// <exception cref="KeyNotFoundException">There is no such kind.</exception>
    public ImmutableArray<IElementPart> PartsOf(string kindId) => _parts[Get(kindId).Id];

    /// <summary>What renames the elements of a kind, or <see langword="null"/> when nothing can.</summary>
    public IElementRenamer? FindRenamer(string kindId) => _byId.GetValueOrDefault(kindId) as IElementRenamer;

    /// <summary>What renames parts that are not elements, such as the values of an enumeration.</summary>
    /// <param name="partKind">See <see cref="IPartRenamer.PartKind"/>.</param>
    public IPartRenamer? FindPart(string partKind) => _byId.ContainsKey(partKind) ? null : Kinds.OfType<IPartRenamer>().FirstOrDefault(kind => kind.PartKind == partKind);

    /// <summary>The element that has a part, or <see langword="null"/> when the id is not the one of a part.</summary>
    public ElementId? OwnerOf(ElementId part)
    {
        ArgumentNullException.ThrowIfNull(part);
        return FindPart(part.Kind) is IElementKind kind && part.Name.Qualifier is { } owner ? new(kind.Id, owner) : null;
    }

    /// <summary>How many elements contain an element of a kind, or a part of one.</summary>
    public int DepthOf(string kindId) => _byId.TryGetValue(kindId, out var kind) ? kind.ParentKinds.Select(parent => DepthOf(parent) + 1).DefaultIfEmpty(0).Max()
        : FindPart(kindId) is IElementKind owner ? DepthOf(owner.Id) + 1
        : 0;

    /// <summary>All kinds, then all facets, that can do something.</summary>
    public IEnumerable<T> OfType<T>()
        where T : IElementPart => Kinds.Concat<IElementPart>(Facets).OfType<T>();

    /// <summary>
    /// Who reads a statement. <c>ALTER TABLE</c> can do several things at once, which different kinds or facets read.
    /// </summary>
    /// <param name="statement">The statement.</param>
    /// <param name="unsupported">What nobody reads. It must be reported, never ignored.</param>
    public ImmutableArray<IStatementBinder> FindBinders(ParsedStatement statement, out ImmutableArray<StatementShape> unsupported)
    {
        var shapes = StatementShape.Of(statement);
        unsupported = [.. shapes.Where(shape => !_binders.ContainsKey(shape))];
        return [.. shapes.Select(shape => _binders.GetValueOrDefault(shape)).OfType<IStatementBinder>().Distinct()];
    }
}
