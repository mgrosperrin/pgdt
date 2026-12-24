using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Package;

namespace PGDT.Compilation;

/// <summary>A Package that a project references.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Mode">What the project does with its elements.</param>
/// <param name="Model">Its Model.</param>
public sealed record ReferencedPackage(string Name, PackageReferenceMode Mode, Model Model);

/// <summary>
/// The elements that the referenced Packages define. Those that a Package itself takes from another one are left out: a
/// project only sees what it references (ADR 0011).
/// </summary>
/// <remarks>
/// During a compilation, all of them have a <see cref="Element.Provider"/>, on every part: their names are resolved, with
/// a search path that can be another one, and their own project has validated them. Those to merge lose it at the end.
/// </remarks>
internal sealed class ReferencedPackages
{
    private readonly Dictionary<ElementId, Provided> _elements = [];
    private readonly HashSet<string> _merged = new(StringComparer.Ordinal);
    private readonly ILookup<ElementId, Dependency> _dependencies;

    public ReferencedPackages(ElementKindRegistry kinds, IEnumerable<ReferencedPackage> packages)
    {
        // A table and a view cannot have the same name.
        var names = new Dictionary<(string Scope, QualifiedName Name, string? Signature), string>();
        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        ImmutableArray<ReferencedPackage> all = [.. packages.OrderBy(package => package.Name, StringComparer.Ordinal)];
        foreach (var package in all)
        {
            var provider = new ElementProvider(ElementProviderKind.Reference, package.Name);
            if (package.Mode == PackageReferenceMode.Merge)
            {
                _merged.Add(package.Name);
            }

            foreach (var element in package.Model.Elements.Where(element => element.Provider is null))
            {
                var name = (kinds.Get(element.Id.Kind).NameScope, element.Id.Name, element.Id.Signature);
                if (!names.TryAdd(name, package.Name))
                {
                    diagnostics.Add(new(CompilationDiagnostics.ProvidedTwice, null, CompilationMessages.PGDT3009(names[name], package.Name, element.Id)));
                    continue;
                }

                var marked = Mark(element, provider);
                _elements.Add(element.Id, new(marked, package.Mode == PackageReferenceMode.Merge ? element : marked));
            }
        }

        var ids = _elements.Values.SelectMany(provided => provided.Element.SelfAndDescendants()).Select(element => element.Id).ToHashSet();
        var dependencies = new List<(ElementId TopLevel, Dependency Dependency)>();
        foreach (var package in all)
        {
            foreach (var dependency in package.Model.Dependencies.Dependencies)
            {
                var topLevel = package.Model.TopLevelOf(dependency.Dependent);
                if (_elements.GetValueOrDefault(topLevel)?.Element.Provider?.Name != package.Name)
                {
                    continue;
                }

                if (ids.Contains(dependency.DependsOn))
                {
                    dependencies.Add((topLevel, dependency));
                }
                else if (package.Mode == PackageReferenceMode.Merge
                    && package.Model.Find(package.Model.TopLevelOf(dependency.DependsOn))?.Provider is { } provider)
                {
                    // Who deploys an element must know what it needs.
                    diagnostics.Add(new(CompilationDiagnostics.MissingFromPackage, null,
                        CompilationMessages.PGDT3012(package.Name, dependency.DependsOn, provider.Name)));
                }
            }
        }

        _dependencies = dependencies.ToLookup(item => item.TopLevel, item => item.Dependency);
        Diagnostics = [.. diagnostics.Distinct()];
    }

    /// <summary>The top-level elements.</summary>
    public IEnumerable<Element> Elements => _elements.Values.Select(provided => provided.Element);

    /// <summary>What is wrong with the references themselves.</summary>
    public ImmutableArray<Diagnostic> Diagnostics { get; }

    /// <summary>Whether the project deploys the elements of a provider.</summary>
    public bool IsMerged(ElementProvider provider) => _merged.Contains(provider.Name);

    /// <summary>What the elements in a top-level element need, as their Package says.</summary>
    public IEnumerable<Dependency> DependenciesOf(ElementId id) => _dependencies[id];

    /// <summary>An element as the Model of the project has it.</summary>
    public Element Finish(Element element) =>
        _elements.TryGetValue(element.Id, out var provided) && ReferenceEquals(provided.Element, element) ? provided.Result
        : element.Provider is { } provider && IsMerged(provider) ? Mark(element, provider: null)
        : element;

    private static Element Mark(Element element, ElementProvider? provider)
    {
        var builder = element.ToBuilder();
        Visit(builder);
        return builder.Build();

        void Visit(ElementBuilder part)
        {
            part.Provider = provider;
            foreach (var child in part.Children)
            {
                Visit(child);
            }
        }
    }

    private sealed record Provided(Element Element, Element Result);
}
