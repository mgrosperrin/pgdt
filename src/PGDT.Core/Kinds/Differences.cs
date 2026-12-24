using System.Collections.Immutable;
using PGDT.Core.Modeling;

namespace PGDT.Core.Kinds;

/// <summary>What would bring the Target in line with the Source.</summary>
public enum DifferenceKind
{
    /// <summary>The Target does not have the element.</summary>
    Create,

    /// <summary>The element has other properties or children, or another name (<see cref="Difference.RenamedFrom"/>).</summary>
    Alter,

    /// <summary>Only the Target has the element.</summary>
    Drop,
}

/// <summary>A property that is not the same on both sides.</summary>
/// <param name="Property">The property, or <see cref="ElementProperty.Comment"/>.</param>
/// <param name="Source">The wanted value, or <see langword="null"/> for the default.</param>
/// <param name="Target">The current value, or <see langword="null"/> for the default.</param>
/// <param name="IsUnverifiable">Whether the values may mean the same.</param>
public sealed record PropertyDifference(
    ElementProperty Property, PropertyValue? Source, PropertyValue? Target, bool IsUnverifiable = false);

/// <summary>What is not the same about one element. An Alter contains the Differences of the children.</summary>
/// <param name="Kind">What to do.</param>
/// <param name="Source">The wanted element, or <see langword="null"/> for a Drop.</param>
/// <param name="Target">The current element, or <see langword="null"/> for a Create.</param>
/// <param name="Properties">The properties that differ, sorted by name; empty for a Create or a Drop.</param>
/// <param name="Children">The Differences of the children, sorted by id; empty for a Create or a Drop.</param>
public sealed record Difference(
    DifferenceKind Kind,
    Element? Source,
    Element? Target,
    ImmutableArray<PropertyDifference> Properties,
    ImmutableArray<Difference> Children)
{
    /// <summary>The element, by its name in the Source when it has one.</summary>
    public ElementId Id => (Source ?? Target)!.Id;

    /// <summary>The current name, when the Refactorlog says that the element is renamed or moved.</summary>
    public ElementId? RenamedFrom => Source is not null && Target is not null && !Source.Id.Equals(Target.Id) ? Target.Id : null;

    /// <summary>The Difference of a property, or <see langword="null"/>.</summary>
    public PropertyDifference? Find(ElementProperty property) =>
        Properties.FirstOrDefault(difference => ReferenceEquals(difference.Property, property));
}

/// <summary>The result of comparing two values.</summary>
public enum ComparisonResult
{
    /// <summary>They mean the same.</summary>
    Equal,

    /// <summary>They do not mean the same.</summary>
    Different,

    /// <summary>Nobody can tell without a database.</summary>
    Unverifiable,
}

/// <summary>Compares some properties in its own way.</summary>
public interface IPropertyComparer : IElementKind
{
    /// <summary>
    /// Compares two values. The whole elements are there for a property whose meaning depends on another one.
    /// </summary>
    /// <returns>The result, or <see langword="null"/> to compare as <see cref="ElementProperty.Comparison"/> says.</returns>
    ComparisonResult? Compare(ElementProperty definition, Element source, Element target);
}

/// <summary>Compares one element of the Source with its counterpart, children included.</summary>
/// <remarks>Matching the elements of two Models, renames and options are the work of the comparison (step 08).</remarks>
public sealed class ElementComparer(ElementKindRegistry kinds)
{
    /// <summary>Compares two elements of the same kind; one can be missing.</summary>
    /// <returns>The Difference, or <see langword="null"/> when there is none.</returns>
    public Difference? Compare(Element? source, Element? target)
    {
        if (source is null || target is null)
        {
            return source is not null ? new(DifferenceKind.Create, source, null, [], [])
                : target is not null ? new(DifferenceKind.Drop, null, target, [], [])
                : null;
        }

        var kind = kinds.Get(source.Id.Kind);
        ImmutableArray<PropertyDifference> properties =
        [
            .. kind.Properties.Add(ElementProperty.Comment)
                .OrderBy(property => property.Name, StringComparer.Ordinal)
                .Select(property => CompareProperty(kind, property, source, target))
                .OfType<PropertyDifference>(),
        ];

        var targetChildren = target.Children.ToDictionary(child => ChildKey(child, target));
        var children = ImmutableArray.CreateBuilder<Difference>();
        foreach (var child in source.Children)
        {
            targetChildren.Remove(ChildKey(child, source), out var targetChild);
            Add(Compare(child, targetChild));
        }

        foreach (var child in targetChildren.Values)
        {
            Add(Compare(null, child));
        }

        return properties.IsEmpty && children.Count == 0 && source.Id.Equals(target.Id)
            ? null
            : new(DifferenceKind.Alter, source, target, properties, [.. children.OrderBy(child => child.Id)]);

        void Add(Difference? difference)
        {
            if (difference is not null)
            {
                children.Add(difference);
            }
        }
    }

    /// <summary>
    /// The name of a child without that of its parent, so that the children of a renamed table are not all new.
    /// </summary>
    private static (string Kind, string Name, string? Signature) ChildKey(Element child, Element parent) =>
        (child.Id.Kind, string.Join('.', child.Id.Name.Parts.Skip(parent.Id.Name.Parts.Length).Select(SqlIdentifier.Quote)), child.Id.Signature);

    private static PropertyDifference? CompareProperty(IElementKind kind, ElementProperty property, Element source, Element target)
    {
        var sourceValue = source.ValueOf(property);
        var targetValue = target.ValueOf(property);
        if (property.Comparison == PropertyComparison.NotCompared
            || Equals(sourceValue, targetValue)
            || (sourceValue is null && property.Absence == PropertyAbsence.Unmanaged))
        {
            return null;
        }

        var result = (kind as IPropertyComparer)?.Compare(property, source, target) ?? Compare(property, sourceValue, targetValue);
        return result == ComparisonResult.Equal
            ? null
            : new(property, sourceValue, targetValue, result == ComparisonResult.Unverifiable);
    }

    private static ComparisonResult Compare(ElementProperty property, PropertyValue? source, PropertyValue? target)
    {
        var areEqual = (property.Comparison, source, target) switch
        {
            (PropertyComparison.IgnoreCase, PropertyValue.Text left, PropertyValue.Text right) =>
                left.Value.Equals(right.Value, StringComparison.OrdinalIgnoreCase),
            (PropertyComparison.UnorderedSet, PropertyValue.List left, PropertyValue.List right) =>
                left.Items.Length == right.Items.Length && left.Items.ToHashSet().SetEquals(right.Items),
            _ => false,
        };

        // A present and a missing expression are different. Two texts need the normalization of step 08.
        return areEqual ? ComparisonResult.Equal
            : property.Comparison == PropertyComparison.Expression && source is not null && target is not null
                ? ComparisonResult.Unverifiable
                : ComparisonResult.Different;
    }
}
