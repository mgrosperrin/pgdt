using System.Collections.Immutable;
using System.Reflection;
using PGDT.Core.Modeling;
using PGDT.Parsing;

namespace PGDT.Core.Kinds;

/// <summary>The element kinds of some assemblies, found by scanning them.</summary>
public sealed class ElementKindRegistry
{
    private readonly Dictionary<string, IElementKind> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<StatementShape, IStatementBinder> _binders = [];

    /// <summary>Creates every class of the assemblies that implements <see cref="IElementKind"/>.</summary>
    /// <exception cref="InvalidOperationException">The kinds are not consistent with each other.</exception>
    public ElementKindRegistry(IEnumerable<Assembly> assemblies)
        : this(assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IElementKind)))
            .Select(type => (IElementKind)Activator.CreateInstance(type, nonPublic: true)!))
    {
    }

    /// <summary>Creates a registry of given kinds, for tests.</summary>
    /// <exception cref="InvalidOperationException">The kinds are not consistent with each other.</exception>
    public ElementKindRegistry(IEnumerable<IElementKind> kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        foreach (var kind in kinds)
        {
            Check(ElementId.IsKindId(kind.Id), $"{kind.GetType().Name} has an invalid id: {kind.Id}");
            Check(_byId.TryAdd(kind.Id, kind), $"Two element kinds have the id {kind.Id}.");
            Check(
                kind.Properties.Add(ElementProperty.Comment).Select(property => property.Name).Distinct().Count() == kind.Properties.Length + 1,
                $"The element kind {kind.Id} has two properties of the same name.");
            foreach (var statement in (kind as IStatementBinder)?.Statements ?? [])
            {
                Check(_binders.TryAdd(statement, (IStatementBinder)kind), $"Two element kinds bind {statement}.");
            }
        }

        // Parents first, so that a reader finds the parent of what it reads.
        Kinds = [.. _byId.Values.OrderBy(Depth).ThenBy(kind => kind.Id, StringComparer.Ordinal)];

        int Depth(IElementKind kind)
        {
            var depth = 0;
            for (var parent = kind.ParentKind; parent is not null; parent = _byId[parent].ParentKind)
            {
                Check(_byId.ContainsKey(parent), $"The element kind {kind.Id} is in the unknown kind {parent}.");
                Check(depth++ < _byId.Count, $"The element kind {kind.Id} contains itself.");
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

    /// <summary>All kinds; a kind comes after the one that contains it.</summary>
    public ImmutableArray<IElementKind> Kinds { get; }

    /// <summary>The kind with an id.</summary>
    /// <exception cref="KeyNotFoundException">There is none.</exception>
    public IElementKind Get(string id) => _byId.TryGetValue(id, out var kind)
        ? kind
        : throw new KeyNotFoundException($"Unknown element kind: {id}");

    /// <summary>All kinds that can do something, in the order of <see cref="Kinds"/>.</summary>
    public IEnumerable<T> OfType<T>()
        where T : IElementKind => Kinds.OfType<T>();

    /// <summary>The kind that reads a statement, or <see langword="null"/> when none does.</summary>
    public IStatementBinder? FindBinder(ParsedStatement statement) => _binders.GetValueOrDefault(StatementShape.Of(statement));
}
