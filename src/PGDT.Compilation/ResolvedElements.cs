using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;

namespace PGDT.Compilation;

/// <summary>
/// The elements after their names are resolved. An element is resolved again only when it changed, or when a name that
/// it looks for now means something else.
/// </summary>
internal sealed class ResolvedElements
{
    private readonly Dictionary<ElementId, ResolvedElement> _elements;

    private ResolvedElements(ResolvedElement[] elements, ProvidedCatalogs provided, int newCount)
    {
        _elements = elements.ToDictionary(element => element.Input.Id);
        Provided = provided;
        NewCount = newCount;
    }

    public ProvidedCatalogs Provided { get; }

    public IEnumerable<Element> Elements => _elements.Values.Select(element => element.Output);

    public IEnumerable<Dependency> Dependencies => _elements.Values.SelectMany(element => element.Dependencies);

    public IEnumerable<Diagnostic> Diagnostics => _elements.Values.SelectMany(element => element.Diagnostics);

    /// <summary>How many elements were not kept from the previous results, for tests.</summary>
    public int NewCount { get; }

    /// <summary>Resolves top-level elements with everything in them.</summary>
    public static ResolvedElements Resolve(
        ImmutableArray<Element> elements, CompilationSettings settings, ProvidedCatalogs provided, ResolvedElements? previous,
        ParallelOptions parallel)
    {
        var symbols = new SymbolTable(settings.Kinds, elements);
        var results = new ResolvedElement[elements.Length];
        var newCount = 0;
        var kept = ReferenceEquals(previous?.Provided, provided) ? previous._elements : [];
        Parallel.For(0, elements.Length, parallel, index =>
        {
            var element = elements[index];
            if (kept.TryGetValue(element.Id, out var known) && IsSame(known.Input, element) && known.Trace.Matches(symbols))
            {
                results[index] = known;
                return;
            }

            Interlocked.Increment(ref newCount);
            results[index] = ResolveOne(element, symbols, settings, provided.Services);
        });
        return new(results, provided, newCount);
    }

    /// <summary>Whether the scripts of the project define a top-level element or something in it.</summary>
    public bool HasPartOfProject(ElementId id) => IsOfProject(_elements[id].Input);

    private static bool IsOfProject(Element element) => element.Provider is null || element.Children.Any(IsOfProject);

    private static ResolvedElement ResolveOne(Element element, SymbolTable symbols, CompilationSettings settings, KindServices services)
    {
        var trace = new SymbolTrace();
        var recorder = symbols.Record(trace);
        var diagnostics = new DiagnosticBag();
        var dependencies = ImmutableArray.CreateBuilder<Dependency>();
        if (element.Provider is not null)
        {
            dependencies.AddRange(settings.Packages.DependenciesOf(element.Id));
            if (!IsOfProject(element))
            {
                return new(element, trace, settings.Packages.Finish(element), dependencies.ToImmutable(), []);
            }
        }

        var builder = element.ToBuilder();
        Visit(builder, element, parent: null);
        return new(element, trace, settings.Packages.Finish(builder.Build()), dependencies.ToImmutable(), diagnostics.ToImmutable());

        void Visit(ElementBuilder part, Element input, Element? parent)
        {
            // The names of a Package are resolved, with its own search path.
            if (input.Provider is null)
            {
                var context = new ResolutionContext(recorder, settings.Options, parent, services);
                foreach (var resolver in settings.Kinds.PartsOf(part.Id.Kind).OfType<IReferenceResolver>())
                {
                    resolver.Resolve(part, context);
                }

                diagnostics.AddRange(context.Diagnostics.ToImmutable());
                dependencies.AddRange(context.Dependencies);
            }

            foreach (var child in input.Children)
            {
                Visit(part.Child(child.Id), child, input);
            }
        }
    }

    /// <summary>Whether two elements are the same at the same place: Diagnostics and dependencies have places too.</summary>
    private static bool IsSame(Element left, Element right) => ReferenceEquals(left, right)
        || (left.Equals(right) && left.SelfAndDescendants().Zip(right.SelfAndDescendants())
            .All(pair => pair.First.Origin == pair.Second.Origin && pair.First.IsNameGenerated == pair.Second.IsNameGenerated));

    private sealed record ResolvedElement(
        Element Input, SymbolTrace Trace, Element Output, ImmutableArray<Dependency> Dependencies, ImmutableArray<Diagnostic> Diagnostics);
}
