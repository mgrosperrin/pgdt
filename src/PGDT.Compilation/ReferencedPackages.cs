using System.Collections.Immutable;
using PGDT.Catalogs;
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
/// Packages to merge can have an element in common, when it is the same (both have merged a third Package) or when an
/// extension brings it: another extension, or a schema. The project then creates it before what needs it, because the
/// extension that would have brought it can now have others, from anywhere, between them.
/// </remarks>
/// <remarks>
/// During a compilation, all of them have a <see cref="Element.Provider"/>, on every part: their names are resolved, with
/// a search path that can be another one, and their own project has validated them. Those to merge lose it at the end.
/// </remarks>
internal sealed class ReferencedPackages
{
    private readonly Dictionary<ElementId, Provided> _elements = [];
    private readonly HashSet<string> _merged = new(StringComparer.Ordinal);
    private readonly HashSet<ElementId> _brought = [];
    private readonly ILookup<ElementId, Dependency> _dependencies;

    public ReferencedPackages(ElementKindRegistry kinds, IEnumerable<ReferencedPackage> packages)
    {
        // A table and a view cannot have the same name.
        var names = new Dictionary<(string Scope, QualifiedName Name, string? Signature), (ReferencedPackage Package, Element Element)>();
        var contents = new List<(ReferencedPackage Package, ILookup<ElementId, Dependency> Dependencies)>();
        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        ImmutableArray<ReferencedPackage> all = [.. packages.OrderBy(package => package.Name, StringComparer.Ordinal)];
        foreach (var package in all)
        {
            var provider = new ElementProvider(ElementProviderKind.Reference, package.Name);
            if (package.Mode == PackageReferenceMode.Merge)
            {
                _merged.Add(package.Name);
            }

            var brought = package.Mode == PackageReferenceMode.Merge
                ? package.Model.Elements.Where(element => element is { Provider: null, ImpliedBy: { } source } && kinds.Get(source.Kind) is ICatalogSource).ToDictionary(element => element.Id)
                : [];

            // The Model makes those between an element and what implies it.
            var needs = package.Model.Dependencies.Dependencies
                .Where(dependency => dependency.Kind != DependencyKind.Automatic || !dependency.DependsOn.Equals(package.Model.Find(dependency.Dependent)?.ImpliedBy))
                .Concat(brought.Values.Select(element => new Dependency(element.ImpliedBy!, element.Id)))
                .ToLookup(dependency => package.Model.TopLevelOf(dependency.Dependent));
            contents.Add((package, needs));
            foreach (var original in package.Model.Elements.Where(element => element.Provider is null))
            {
                var isBrought = brought.ContainsKey(original.Id);
                var element = isBrought ? WithoutSource(original) : original;
                var name = (kinds.Get(element.Id.Kind).NameScope, element.Id.Name, element.Id.Signature);
                if (names.TryGetValue(name, out var first))
                {
                    // As in one project, what someone wrote or deploys wins over what an extension brings.
                    var areMerged = package.Mode == PackageReferenceMode.Merge && first.Package.Mode == PackageReferenceMode.Merge;
                    var isReplaced = _brought.Contains(element.Id) && !isBrought;
                    var isUseless = isBrought && !_brought.Contains(element.Id);
                    if (!isReplaced && !isUseless && !(areMerged && IsSame(first.Element, element)))
                    {
                        diagnostics.Add(new(CompilationDiagnostics.ProvidedTwice, null, CompilationMessages.PGDT3009(first.Package.Name, package.Name, element.Id)));
                        continue;
                    }

                    if (!isReplaced)
                    {
                        continue;
                    }

                    _elements.Remove(element.Id);
                    _brought.Remove(element.Id);
                }

                names[name] = (package, element);
                if (isBrought)
                {
                    _brought.Add(element.Id);
                }

                var marked = Mark(element, provider);
                _elements.Add(element.Id, new(marked, package.Mode == PackageReferenceMode.Merge ? element : marked));
            }
        }

        var ids = _elements.Values.SelectMany(provided => provided.Element.SelfAndDescendants()).Select(element => element.Id).ToHashSet();
        var dependencies = new List<(ElementId TopLevel, Dependency Dependency)>();
        foreach (var (package, needs) in contents)
        {
            foreach (var (topLevel, dependency) in needs.SelectMany(group => group.Select(dependency => (group.Key, dependency))))
            {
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

        // The same text can mean two things, with two search paths: what it needs says which one.
        bool IsSame(Element left, Element right) => kinds.Get(left.Id.Kind) is ICatalogSource
            ? left.Comment == right.Comment && Compared(left).SequenceEqual(Compared(right))
            : left.Equals(right) && Needs(names[(kinds.Get(left.Id.Kind).NameScope, left.Id.Name, left.Id.Signature)].Package, left).SetEquals(Needs(contents[^1].Package, right));

        // CASCADE only says how to create an extension.
        IEnumerable<KeyValuePair<string, PropertyValue>> Compared(Element element)
        {
            var others = kinds.PartsOf(element.Id.Kind).SelectMany(part => part.Properties)
                .Where(property => property.Comparison == PropertyComparison.NotCompared).Select(property => property.Name).ToHashSet();
            return element.Values.Where(value => !others.Contains(value.Key));
        }

        HashSet<(ElementId, ElementId, DependencyKind)> Needs(ReferencedPackage package, Element element) =>
            [.. contents.Find(content => content.Package == package).Dependencies[element.Id].Select(dependency => (dependency.Dependent, dependency.DependsOn, dependency.Kind))];
    }

    /// <summary>The top-level elements.</summary>
    public IEnumerable<Element> Elements => _elements.Values.Select(provided => provided.Element);

    /// <summary>What is wrong with the references themselves.</summary>
    public ImmutableArray<Diagnostic> Diagnostics { get; }

    /// <summary>Whether the project deploys the elements of a provider.</summary>
    public bool IsMerged(ElementProvider provider) => _merged.Contains(provider.Name);

    /// <summary>
    /// Whether an element is only there because an extension of a merged Package brings it: the project can define it.
    /// </summary>
    public bool IsBroughtByExtension(ElementId id) => _brought.Contains(id);

    /// <summary>What the elements in a top-level element need, as their Package says.</summary>
    public IEnumerable<Dependency> DependenciesOf(ElementId id) => _dependencies[id];

    /// <summary>An element as the Model of the project has it.</summary>
    public Element Finish(Element element) =>
        _elements.TryGetValue(element.Id, out var provided) && ReferenceEquals(provided.Element, element) ? provided.Result
        : element.Provider is { } provider && IsMerged(provider) ? Mark(element, provider: null)
        : element;

    private static Element WithoutSource(Element element)
    {
        var builder = element.ToBuilder();
        builder.ImpliedBy = null;
        return builder.Build();
    }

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
