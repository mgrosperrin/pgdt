using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Core.Options;

namespace PGDT.Core.Kinds;

/// <summary>Knows which elements PostgreSQL creates along with an element: a row type, the sequence of a serial column.</summary>
public interface IImplicitElementSource : IElementKind
{
    /// <summary>
    /// The top-level elements that exist because this one does. Set <see cref="ElementBuilder.ImpliedBy"/> of each.
    /// </summary>
    IEnumerable<ElementBuilder> GetImplicitElements(Element element);
}

/// <summary>Finds what an element uses, once all elements are known.</summary>
public interface IReferenceResolver : IElementKind
{
    /// <summary>
    /// Adds the dependencies of an element, and replaces the names in its properties by the ids or qualified names
    /// they stand for. Children are resolved with their parent, by the parent's kind.
    /// </summary>
    void Resolve(ElementBuilder element, ResolutionContext context);
}

/// <summary>Every element that a name can mean: those of the project, implicit ones and provided ones.</summary>
public sealed class SymbolTable
{
    private readonly ILookup<(string Kind, QualifiedName Name), ElementId> _ids;

    /// <summary>Creates a table from the ids of all elements, children included.</summary>
    public SymbolTable(IEnumerable<ElementId> ids) => _ids = ids.Distinct().Order().ToLookup(id => (id.Kind, id.Name));

    /// <summary>The elements with a name; several when they have signatures.</summary>
    public IEnumerable<ElementId> Find(string kind, QualifiedName name) => _ids[(kind, name)];
}

/// <summary>Resolves names and collects dependencies. One instance per element.</summary>
public sealed class ResolutionContext(SymbolTable symbols, ProjectOptions options)
{
    private const string SystemSchema = "pg_catalog";

    private readonly List<Dependency> _dependencies = [];

    /// <summary>The settings of the project.</summary>
    public ProjectOptions Options { get; } = options;

    /// <summary>Where to report a name that means nothing.</summary>
    public DiagnosticBag Diagnostics { get; } = new();

    /// <summary>The dependencies found so far.</summary>
    public IReadOnlyList<Dependency> Dependencies => _dependencies;

    /// <summary>
    /// The elements that a name in a script means. A name of one part is looked for in <c>pg_catalog</c>, then in the
    /// search path; the first schema that has it wins, as in PostgreSQL.
    /// </summary>
    /// <param name="name">The name as written, folded.</param>
    /// <param name="kinds">The kinds that are possible here: a table or a view after <c>FROM</c>.</param>
    /// <returns>One element, several when they have signatures, or none.</returns>
    public ImmutableArray<ElementId> Find(QualifiedName name, params ReadOnlySpan<string> kinds)
    {
        ArgumentNullException.ThrowIfNull(name);
        ImmutableArray<QualifiedName> candidates = name.Parts.Length > 1
            ? [name]
            : [new(SystemSchema, name.Name), .. Options.SearchPath.Where(schema => schema != SystemSchema).Select(schema => new QualifiedName(schema, name.Name))];
        foreach (var candidate in candidates)
        {
            var found = ImmutableArray.CreateBuilder<ElementId>();
            foreach (var kind in kinds)
            {
                found.AddRange(symbols.Find(kind, candidate));
            }

            if (found.Count > 0)
            {
                return found.ToImmutable();
            }
        }

        return [];
    }

    /// <summary>Records that an element, or one of its children, needs another one.</summary>
    public void AddDependency(
        ElementId dependent, ElementId dependsOn, DependencyKind kind = DependencyKind.Normal, bool isBreakable = false,
        SourceLocation? location = null) => _dependencies.Add(new(dependent, dependsOn, kind, isBreakable, location));
}

/// <summary>Checks the rules that the syntax and the names do not cover.</summary>
public interface IElementValidator : IElementKind
{
    /// <summary>Checks one element. Children are checked with their parent, by the parent's kind.</summary>
    void Validate(Element element, ValidationContext context);
}

/// <summary>What a validator can see. Safe to share between threads.</summary>
public sealed class ValidationContext(Model model, ProjectOptions options)
{
    /// <summary>The whole Model, resolved.</summary>
    public Model Model { get; } = model;

    /// <summary>The settings of the project.</summary>
    public ProjectOptions Options { get; } = options;

    /// <summary>Where to report.</summary>
    public DiagnosticBag Diagnostics { get; } = new();
}
