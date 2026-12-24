using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Options;

namespace PGDT.TestKit.ToyKinds;

/// <summary>
/// Puts together what the statements say, in any order: gives every element its final id, then merges. The real one is
/// step 05.
/// </summary>
internal sealed class ToyAssembler(ElementKindRegistry kinds, ProjectOptions options, DiagnosticBag diagnostics)
{
    private readonly SortedDictionary<ElementId, ElementBuilder> _elements = [];

    public ImmutableArray<Element> Assemble(IReadOnlyCollection<BoundElement> bound)
    {
        // Signatures can use any name of the project, but no name depends on a signature.
        var definitions = bound.Where(item => item is { IsSupplement: false, Target: null }).Select(item => item.Element).ToArray();
        var context = new ResolutionContext(new(kinds, definitions), options);
        foreach (var definition in definitions)
        {
            Define(definition, ResolveSignature(definition.Id.Kind, definition.Id.Signature));
        }

        foreach (var child in bound.Where(item => item is { IsSupplement: false, Target: not null }))
        {
            if (Find(child.Target!, child.Element) is not { } parent || !kinds.Get(child.Element.Id.Kind).ParentKinds.Contains(parent.Id.Kind))
            {
                ReportUnknown(child.Target!, child.Element);
                continue;
            }

            var id = new ElementId(child.Element.Id.Kind, parent.Id.Name.Append(child.Element.Id.Name.Name), child.Element.Id.Signature);
            if (parent.HasChild(id))
            {
                ReportDuplicate(child.Element);
                continue;
            }

            parent.Child(id).Merge(child.Element.ToBuilder().WithId(id).Build());
        }

        GenerateNames();
        AddImplicitElements();
        foreach (var supplement in bound.Where(item => item.IsSupplement))
        {
            if (Find(supplement.Target!, supplement.Element) is not { } element)
            {
                ReportUnknown(supplement.Target!, supplement.Element);
                continue;
            }

            foreach (var conflict in element.Merge(supplement.Element.ToBuilder().WithId(element.Id).Build()))
            {
                diagnostics.Add(new(Toy.Conflict, supplement.Element.Origin, Toy.ConflictMessage(conflict, element.Id)));
            }
        }

        return [.. _elements.Values.Select(element => element.Build())];

        string? ResolveSignature(string kind, string? signature) =>
            signature is not null && kinds.Get(kind) is ISignatureResolver resolver ? resolver.ResolveSignature(signature, context) : signature;

        void Define(Element element, string? signature)
        {
            var id = new ElementId(element.Id.Kind, element.Id.Name, signature);
            if (_elements.Values.Any(other => Scope(other.Id) == Scope(id) && other.Id.Name.Equals(id.Name) && other.Id.Signature == signature))
            {
                ReportDuplicate(element);
                return;
            }

            _elements.Add(id, element.ToBuilder().WithId(id));
        }
    }

    private ElementBuilder? Find(ElementTarget target, Element origin)
    {
        if (target.Parent is { } parentTarget)
        {
            return Find(parentTarget, origin)?.Children.FirstOrDefault(child => Scope(child.Id) == target.NameScope && child.Id.Name.Name == target.Name.Name);
        }

        var context = new ResolutionContext(new(kinds, _elements.Values.Select(element => element.Build())), options);
        var signature = target.Signature is null ? null
            : kinds.OfType<ISignatureResolver>().First(kind => kind.NameScope == target.NameScope).ResolveSignature(target.Signature, context);
        return context.FindAll(target.Name, target.NameScope).Where(id => id.Signature == signature).Select(id => _elements[id]).FirstOrDefault();
    }

    private void GenerateNames()
    {
        var context = new NamingContext(IsUsed);
        foreach (var element in _elements.Values.ToArray())
        {
            foreach (var child in element.Children.Where(child => child.IsNameGenerated).ToArray())
            {
                element.RemoveChild(child.Id);
                var name = ((INameGenerator)kinds.Get(child.Id.Kind)).GenerateName(child.Build(), element.Build(), context);
                var id = new ElementId(child.Id.Kind, name);
                element.Child(id).Merge(child.WithId(id).Build());
            }
        }
    }

    private void AddImplicitElements()
    {
        var context = new NamingContext(IsUsed);
        foreach (var element in _elements.Values.ToArray())
        {
            foreach (var implicitElement in (kinds.Get(element.Id.Kind) as IImplicitElementSource)?.GetImplicitElements(element.Build(), context) ?? [])
            {
                _elements.TryAdd(implicitElement.Id, implicitElement);
            }
        }
    }

    private bool IsUsed(string scope, QualifiedName name) => _elements.Values
        .SelectMany(element => element.Children.Append(element))
        .Any(element => Scope(element.Id) == scope && element.Id.Name.Equals(name));

    private string Scope(ElementId id) => kinds.Get(id.Kind).NameScope;

    private void ReportDuplicate(Element element) =>
        diagnostics.Add(new(Toy.Duplicate, element.Origin, ToyMessages.PGDT9005(element.Id.ToDisplay())));

    private void ReportUnknown(ElementTarget target, Element element) =>
        diagnostics.Add(new(Toy.UnknownName, element.Origin, Toy.UnknownNameMessage(target.FullName)));
}
