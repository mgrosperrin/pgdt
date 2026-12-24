using System.Collections.Immutable;
using PGDT.Core.Modeling;
using PGDT.Core.Options;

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
/// <param name="IsRenamed">
/// Whether the Refactorlog says that the element itself has another name. When only what contains it is renamed, the
/// ids are different but this is <see langword="false"/>.
/// </param>
public sealed record Difference(
    DifferenceKind Kind,
    Element? Source,
    Element? Target,
    ImmutableArray<PropertyDifference> Properties,
    ImmutableArray<Difference> Children,
    bool IsRenamed = false)
{
    /// <summary>
    /// The element, by the name it has once what contains it is renamed: the id in the Source when it is there. Until
    /// then, as in the phase <see cref="OperationPhase.Early"/>, its name is the one of <see cref="Target"/>.
    /// </summary>
    public ElementId Id { get; init; } = (Source ?? Target)!.Id;

    /// <summary>The current id, when the element itself is renamed or moved.</summary>
    public ElementId? RenamedFrom => IsRenamed ? Target!.Id : null;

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
public interface IPropertyComparer : IElementPart
{
    /// <summary>
    /// Compares two values of a property of this part. The whole elements are there for a property whose meaning
    /// depends on another one. Also called when the property is not specified or the values are equal.
    /// </summary>
    /// <returns>The result, or <see langword="null"/> to compare as the property says.</returns>
    ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context);
}

/// <summary>What a comparison can see. Immutable.</summary>
public sealed class ComparisonContext : KindContext
{
    private readonly Dictionary<ElementId, ElementId> _newIds = [];

    /// <summary>Creates a context.</summary>
    /// <param name="source">The wanted structure.</param>
    /// <param name="target">The current structure.</param>
    /// <param name="options">The options of the comparison.</param>
    /// <param name="renames">What the Refactorlog renames or moves, from the id in the Target to the id in the Source.</param>
    /// <param name="services">What else the phase gives.</param>
    /// <exception cref="ArgumentException">
    /// A new name is the one of another element of the Target that keeps it: the rename cannot be applied.
    /// </exception>
    public ComparisonContext(
        Model source, Model target, OptionSet? options = null, IEnumerable<KeyValuePair<ElementId, ElementId>>? renames = null,
        KindServices? services = null)
        : base(services)
    {
        ArgumentNullException.ThrowIfNull(target);
        Source = source;
        Target = target;
        Options = options ?? OptionSet.Default;
        var given = new Dictionary<ElementId, ElementId>(renames ?? []);
        if (given.Count > 0)
        {
            var newIds = new HashSet<ElementId>();
            foreach (var element in target.Elements)
            {
                Rename(element, given.GetValueOrDefault(element.Id, element.Id), newIds);
            }
        }

        void Rename(Element element, ElementId newId, HashSet<ElementId> newIds)
        {
            if (!newIds.Add(newId))
            {
                throw new ArgumentException($"Two elements of the Target would be {newId}.", nameof(renames));
            }

            if (!newId.Equals(element.Id))
            {
                _newIds.Add(element.Id, newId);
            }

            foreach (var child in element.Children)
            {
                Rename(child, given.GetValueOrDefault(child.Id) ?? child.Id.Rebase(element.Id, newId), newIds);
            }
        }
    }

    /// <summary>The wanted structure.</summary>
    public Model Source { get; }

    /// <summary>The current structure.</summary>
    public Model Target { get; }

    /// <summary>The options of the comparison.</summary>
    public OptionSet Options { get; }

    /// <summary>
    /// The id that an element of the Target has in the Source: the same unless it, or what contains it, is renamed.
    /// </summary>
    public ElementId ToSource(ElementId targetId) => _newIds.GetValueOrDefault(targetId, targetId);

    /// <summary>A value of the Target, where references follow renames.</summary>
    internal PropertyValue? ToSource(PropertyValue? value) => _newIds.Count == 0 ? value : value switch
    {
        PropertyValue.Reference reference => new PropertyValue.Reference(ToSource(reference.Value)),
        PropertyValue.List list => new PropertyValue.List([.. list.Items.Select(item => ToSource(item)!)]),
        PropertyValue.Map map => new PropertyValue.Map(map.Entries.Select(entry => KeyValuePair.Create(entry.Key, ToSource(entry.Value)!))),
        _ => value,
    };
}

/// <summary>Compares one element of the Source with its counterpart, children included.</summary>
/// <remarks>Matching the elements of two Models, reading the Refactorlog and the options are the work of step 08.</remarks>
public sealed class ElementComparer(ElementKindRegistry kinds, ComparisonContext context)
{
    /// <summary>Compares two top-level elements of the same kind; one can be missing.</summary>
    /// <returns>The Difference, or <see langword="null"/> when there is none.</returns>
    public Difference? Compare(Element? source, Element? target) =>
        Compare(source, target, isRenamed: source is not null && target is not null && !source.Id.Equals(target.Id));

    private Difference? Compare(Element? source, Element? target, bool isRenamed)
    {
        if (source is null || target is null)
        {
            return source is not null ? new(DifferenceKind.Create, source, null, [], [])
                : target is not null ? new(DifferenceKind.Drop, null, target, [], []) { Id = context.ToSource(target.Id) }
                : null;
        }

        ImmutableArray<PropertyDifference> properties =
        [
            .. kinds.PartsOf(source.Id.Kind)
                .SelectMany(part => part.Properties.Select(property => (Part: part, Property: property)))
                .Append((kinds.Get(source.Id.Kind), ElementProperty.Comment))
                .OrderBy(item => item.Property.Name, StringComparer.Ordinal)
                .Select(item => CompareProperty(item.Part, item.Property, source, target))
                .OfType<PropertyDifference>(),
        ];

        var targetChildren = target.Children.ToDictionary(child => context.ToSource(child.Id));
        var children = ImmutableArray.CreateBuilder<Difference>();
        foreach (var child in source.Children)
        {
            targetChildren.Remove(child.Id, out var match);
            Add(Compare(child, match, isRenamed: match is not null && !match.Id.Rebase(target.Id, source.Id).Equals(child.Id)));
        }

        foreach (var child in targetChildren.Values)
        {
            Add(Compare(null, child));
        }

        return properties.IsEmpty && children.Count == 0 && !isRenamed
            ? null
            : new(DifferenceKind.Alter, source, target, properties, [.. children.OrderBy(child => child.Id)], isRenamed);

        void Add(Difference? difference)
        {
            if (difference is not null)
            {
                children.Add(difference);
            }
        }
    }

    private PropertyDifference? CompareProperty(IElementPart part, ElementProperty property, Element source, Element target)
    {
        if (property.Comparison == PropertyComparison.NotCompared)
        {
            return null;
        }

        var sourceValue = source.ValueOf(property);
        var targetValue = target.ValueOf(property);
        var result = (part as IPropertyComparer)?.Compare(property, source, target, context)
            ?? Compare(property, sourceValue, context.ToSource(targetValue));
        return result == ComparisonResult.Equal
            ? null
            : new(property, sourceValue, targetValue, result == ComparisonResult.Unverifiable);
    }

    private static ComparisonResult Compare(ElementProperty property, PropertyValue? source, PropertyValue? target)
    {
        var areEqual = Equals(source, target)
            || (source is null && property.Absence == PropertyAbsence.Unmanaged)
            || (property.Comparison, source, target) switch
            {
                (PropertyComparison.IgnoreCase, PropertyValue.Text left, PropertyValue.Text right) =>
                    left.Value.Equals(right.Value, StringComparison.OrdinalIgnoreCase),
                (PropertyComparison.UnorderedSet, PropertyValue.List left, PropertyValue.List right) =>
                    left.Items.ToHashSet().SetEquals(right.Items),
                _ => false,
            };

        // A present and a missing expression are different. Two texts need the normalization of step 08.
        return areEqual ? ComparisonResult.Equal
            : property.Comparison == PropertyComparison.Expression && source is not null && target is not null
                ? ComparisonResult.Unverifiable
                : ComparisonResult.Different;
    }
}
