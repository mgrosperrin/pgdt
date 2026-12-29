using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Core.Options;

namespace PGDT.Core.Kinds;

/// <summary>
/// For a kind whose ids have a signature. The types in it can be names without a schema, known only when all
/// statements are read; the same routine must have the same id however it is written.
/// </summary>
public interface ISignatureResolver : IElementKind
{
    /// <summary>
    /// The signature with every type named in the one way that the kind uses, which is also that of its catalog reader.
    /// Called for definitions and for the statements that refer to them, before anything uses the ids.
    /// </summary>
    /// <param name="signature">The signature as bound.</param>
    /// <param name="context">
    /// Looks names up. A name that means nothing stays as it is: <see cref="IReferenceResolver"/> reports it.
    /// </param>
    string ResolveSignature(string signature, ResolutionContext context);

    /// <summary>The signature once something is renamed, such as a type.</summary>
    /// <param name="signature">The signature, already resolved.</param>
    /// <param name="names">What has another name.</param>
    string RenameInSignature(string signature, RenamedNames names) => signature;
}

/// <summary>
/// For a kind whose elements can have no name in the script. PostgreSQL then makes one that nothing else has, so the
/// other names must be known.
/// </summary>
public interface INameGenerator : IElementKind
{
    /// <summary>
    /// The name PostgreSQL gives to an element with <see cref="Element.IsNameGenerated"/>. Called for one element after
    /// the other, sorted by provisional id; the context knows the names already given.
    /// </summary>
    /// <param name="element">The element, under a provisional id that is unique in its statement.</param>
    /// <param name="parent">What contains it, for a child.</param>
    /// <param name="context">Knows the names in use.</param>
    QualifiedName GenerateName(Element element, Element? parent, NamingContext context);
}

/// <summary>Knows the names in use.</summary>
public sealed class NamingContext(Func<string, QualifiedName, bool> isUsed, KindServices? services = null) : KindContext(services)
{
    /// <summary>Whether an element of a name scope has a name.</summary>
    public bool IsUsed(string scope, QualifiedName name) => isUsed(scope, name);
}

/// <summary>Knows which elements PostgreSQL creates along with an element: a row type, the sequence of a serial column.</summary>
public interface IImplicitElementSource : IElementKind
{
    /// <summary>
    /// The top-level elements that exist because this one does. Set <see cref="ElementBuilder.ImpliedBy"/> of each.
    /// </summary>
    IEnumerable<ElementBuilder> GetImplicitElements(Element element, NamingContext context);
}

/// <summary>Finds what an element uses, once all elements are known.</summary>
public interface IReferenceResolver : IElementPart
{
    /// <summary>
    /// Adds the dependencies of an element, and replaces the names in its properties by the ids or qualified names
    /// they stand for. Called for every element that the part applies to, children included, parents first.
    /// </summary>
    void Resolve(ElementBuilder element, ResolutionContext context);
}

/// <summary>Every element that a name can mean: those of the project, implicit ones and provided ones.</summary>
public sealed class SymbolTable
{
    private readonly Dictionary<ElementId, Element> _elements;
    private readonly ILookup<(string NameScope, QualifiedName Name), ElementId> _ids;
    private readonly SymbolTrace? _trace;

    /// <summary>Creates a table of elements and of everything in them, as they are before names are resolved.</summary>
    public SymbolTable(ElementKindRegistry kinds, IEnumerable<Element> elements)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        _elements = [];
        foreach (var element in elements.SelectMany(element => element.SelfAndDescendants()))
        {
            _elements.TryAdd(element.Id, element);
        }

        _ids = _elements.Values.OrderBy(element => element.Id).SelectMany(element =>
        {
            var kind = kinds.Get(element.Id.Kind);
            return kind.GetOtherNames(element).Where(name => name.IsReference).Select(name => (Key: (name.Scope, name.Name), element.Id))
                .Prepend((Key: (kind.NameScope, element.Id.Name), element.Id));
        }).ToLookup(item => item.Key, item => item.Id);
    }

    private SymbolTable(SymbolTable table, SymbolTrace trace)
    {
        _elements = table._elements;
        _ids = table._ids;
        _trace = trace;
    }

    /// <summary>The elements with a complete name; several when they have signatures.</summary>
    public IEnumerable<ElementId> Find(string scope, QualifiedName name)
    {
        var found = _ids[(scope, name)];
        if (_trace is not null)
        {
            _trace.Names[(scope, name)] = [.. found];
        }

        return found;
    }

    /// <summary>
    /// The element with an id, or <see langword="null"/>. Do not use its <see cref="Element.Origin"/> to resolve another
    /// element: what is resolved is kept when only the place of the other one changes.
    /// </summary>
    public Element? Find(ElementId id)
    {
        var found = _elements.GetValueOrDefault(id);
        if (_trace is not null)
        {
            _trace.Elements[id] = found;
        }

        return found;
    }

    /// <summary>The same table, which also records what it is asked.</summary>
    public SymbolTable Record(SymbolTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        return new(this, trace);
    }
}

/// <summary>
/// The questions asked to a <see cref="SymbolTable"/> and its answers, to know later whether another table would give
/// the same ones. Not thread-safe while it records.
/// </summary>
public sealed class SymbolTrace
{
    internal Dictionary<(string NameScope, QualifiedName Name), ImmutableArray<ElementId>> Names { get; } = [];

    internal Dictionary<ElementId, Element?> Elements { get; } = [];

    /// <summary>Whether a table answers the same to all questions.</summary>
    public bool Matches(SymbolTable symbols)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        return Names.All(asked => symbols.Find(asked.Key.NameScope, asked.Key.Name).SequenceEqual(asked.Value))
            && Elements.All(asked => Equals(symbols.Find(asked.Key), asked.Value));
    }
}

/// <summary>Resolves names and collects dependencies. One instance per element.</summary>
public sealed class ResolutionContext(SymbolTable symbols, ProjectOptions options, Element? parent = null, KindServices? services = null)
    : KindContext(services)
{
    private readonly List<Dependency> _dependencies = [];

    /// <summary>The settings of the project.</summary>
    public ProjectOptions Options { get; } = options;

    /// <summary>What contains the element, before its own names were resolved; for a child.</summary>
    public Element? Parent { get; } = parent;

    /// <summary>All elements, before their names were resolved.</summary>
    public SymbolTable Symbols { get; } = symbols;

    /// <summary>Where to report a name that means nothing.</summary>
    public DiagnosticBag Diagnostics { get; } = new();

    /// <summary>The dependencies found so far.</summary>
    public IReadOnlyList<Dependency> Dependencies => _dependencies;

    /// <summary>
    /// The elements that a name in a script means. A name of one part is looked for in <c>pg_catalog</c>, then in the
    /// search path; the first schema that has it wins, as in PostgreSQL. It can also be an object without a schema.
    /// </summary>
    /// <param name="name">The name as written, folded.</param>
    /// <param name="scopes">
    /// The sets of names that are possible here (<see cref="IElementKind.NameScope"/>). What is found may be of a kind
    /// that is not allowed, such as an index after <c>FROM</c>: PostgreSQL does not look further, and reports it.
    /// </param>
    /// <returns>One element, several when they have signatures, or none.</returns>
    public ImmutableArray<ElementId> Find(QualifiedName name, params ReadOnlySpan<string> scopes)
    {
        foreach (var candidate in Options.GetCandidates(name))
        {
            if (FindIn(candidate, scopes) is { IsEmpty: false } found)
            {
                return found;
            }
        }

        return [];
    }

    /// <summary>
    /// The elements with a name in every schema of the search path, in its order. For routines and operators, where
    /// the arguments choose among all of them.
    /// </summary>
    public ImmutableArray<ElementId> FindAll(QualifiedName name, params ReadOnlySpan<string> scopes)
    {
        var found = ImmutableArray.CreateBuilder<ElementId>();
        foreach (var candidate in Options.GetCandidates(name))
        {
            found.AddRange(FindIn(candidate, scopes));
        }

        return found.ToImmutable();
    }

    /// <summary>Records that an element needs another one.</summary>
    public void AddDependency(
        ElementId dependent, ElementId dependsOn, DependencyKind kind = DependencyKind.Normal, bool isBreakable = false,
        SourceLocation? location = null) => _dependencies.Add(new(dependent, dependsOn, kind, isBreakable, location));

    private ImmutableArray<ElementId> FindIn(QualifiedName name, ReadOnlySpan<string> scopes)
    {
        var found = ImmutableArray.CreateBuilder<ElementId>();
        foreach (var scope in scopes)
        {
            found.AddRange(Symbols.Find(scope, name));
        }

        return found.ToImmutable();
    }
}

/// <summary>Checks the rules that the syntax and the names do not cover.</summary>
public interface IElementValidator : IElementPart
{
    /// <summary>Checks one element. Called for every element that the part applies to, children included.</summary>
    void Validate(Element element, ValidationContext context);
}

/// <summary>What a validator can see. Safe to share between threads.</summary>
public sealed class ValidationContext(Model model, ProjectOptions options, KindServices? services = null) : KindContext(services)
{
    /// <summary>The whole Model, resolved.</summary>
    public Model Model { get; } = model;

    /// <summary>The settings of the project.</summary>
    public ProjectOptions Options { get; } = options;

    /// <summary>Where to report.</summary>
    public DiagnosticBag Diagnostics { get; } = new();
}
