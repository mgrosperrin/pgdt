using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Core.Refactoring;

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
    ElementProperty Property, PropertyValue? Source, PropertyValue? Target, bool IsUnverifiable = false)
{
    /// <summary>
    /// What the current value uses and that is dropped before the new version of it exists: the value must first go, with
    /// an operation that says so (<see cref="Operation.Leaves"/>), and the new one comes after.
    /// </summary>
    public ImmutableArray<ElementId> Leaves { get; init; } = [];
}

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
    /// <summary>The element. It has this name on both sides: what the Refactorlog renames comes before the rest.</summary>
    public ElementId Id { get; init; } = (Source ?? Target)!.Id;

    /// <summary>
    /// Why the element is dropped and created again although it could stay: something that it needs is. Set by the
    /// planner, <see langword="null"/> after a comparison.
    /// </summary>
    public Message? Recreation { get; init; }

    /// <summary>
    /// The current id, when the Refactorlog says that the element itself has another name, and not only what contains it.
    /// </summary>
    public ElementId? RenamedFrom { get; init; }

    /// <summary>
    /// What has another name in the element without being an element, such as a value of an enumeration, from the old id
    /// to the new one.
    /// </summary>
    public ImmutableArray<(ElementId From, ElementId To)> RenamedParts { get; init; } = [];

    /// <summary>Whether the element or something in it has another name.</summary>
    public bool HasRenames => RenamedFrom is not null || !RenamedParts.IsEmpty;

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

/// <summary>What can go wrong when a Difference is deployed.</summary>
public enum RiskKind
{
    /// <summary>Stored data can disappear.</summary>
    DataLoss,

    /// <summary>The server can refuse it, depending on who asks.</summary>
    Privileges,

    /// <summary>The server can refuse it, depending on the data. Nothing is lost then.</summary>
    Refusal,
}

/// <summary>A risk of a Difference.</summary>
/// <param name="Kind">Its family.</param>
/// <param name="Description">What can happen, for people.</param>
public sealed record DifferenceRisk(RiskKind Kind, Message Description);

/// <summary>Knows what is dangerous about the Differences of some elements.</summary>
public interface IRiskAssessor : IElementPart
{
    /// <summary>The risks of a Difference, without those of its children, which are asked for separately.</summary>
    IEnumerable<DifferenceRisk> AssessRisks(Difference difference, ComparisonContext context);
}

/// <summary>Something wrong between the two sides that no Difference shows.</summary>
/// <param name="Element">The element of the Source that it is about. When the options leave it out, nobody hears of it.</param>
/// <param name="Diagnostic">What is wrong.</param>
public sealed record ComparisonProblem(ElementId Element, Diagnostic Diagnostic);

/// <summary>Knows when an element cannot be the same on both sides, or cannot become so, although nothing in it shows it.</summary>
public interface IComparisonGuard : IElementPart
{
    /// <summary>
    /// What is wrong. Asked for each element that both sides have, even without a Difference or when the options leave it
    /// out: others can use it.
    /// </summary>
    IEnumerable<ComparisonProblem> Check(Element source, Element target, ComparisonContext context);
}

/// <summary>Compares the values of all properties that have the same <see cref="PropertyComparison"/>.</summary>
public interface IPropertyNormalizer
{
    /// <summary>The properties that it is for.</summary>
    PropertyComparison Comparison { get; }

    /// <summary>Compares two values that are not written in the same way.</summary>
    ComparisonResult Compare(PropertyValue source, PropertyValue target);

    /// <summary>The usual way to write a value, for people and for the ids of Differences.</summary>
    string Normalize(PropertyValue value);
}

/// <summary>The normalizers of a comparison. A service of <see cref="ComparisonContext"/>.</summary>
public sealed class PropertyNormalizers(params IEnumerable<IPropertyNormalizer> normalizers)
{
    private readonly Dictionary<PropertyComparison, IPropertyNormalizer> _normalizers = normalizers.ToDictionary(normalizer => normalizer.Comparison);

    /// <summary>The normalizer of a property, or <see langword="null"/>.</summary>
    public IPropertyNormalizer? Find(ElementProperty property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return _normalizers.GetValueOrDefault(property.Comparison);
    }

    /// <summary>The usual way to write a value.</summary>
    public string Normalize(ElementProperty property, PropertyValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Find(property)?.Normalize(value) ?? value.ToString()!;
    }
}

/// <summary>What a comparison can see. Immutable.</summary>
public sealed class ComparisonContext : KindContext
{
    private readonly HashSet<ElementProperty> _ignored;

    /// <summary>Creates a context.</summary>
    /// <param name="source">The wanted structure.</param>
    /// <param name="renames">The current structure, with what it renames first.</param>
    /// <param name="options">The options of the comparison.</param>
    /// <param name="services">What else the phase gives.</param>
    public ComparisonContext(Model source, TargetRenames renames, OptionSet? options = null, KindServices? services = null)
        : base(services)
    {
        ArgumentNullException.ThrowIfNull(renames);
        Source = source;
        Renames = renames;
        Options = options ?? OptionSet.Default;
        _ignored = [.. Options.IgnoredProperties];
    }

    /// <summary>The wanted structure.</summary>
    public Model Source { get; }

    /// <summary>
    /// The current structure, where everything already has the name that the Refactorlog gives it: an element has the
    /// same id on both sides.
    /// </summary>
    public Model Target => Renames.After;

    /// <summary>What the deployment renames before anything else, and the names in the database until then.</summary>
    public TargetRenames Renames { get; }

    /// <summary>The options of the comparison.</summary>
    public OptionSet Options { get; }

    /// <summary>
    /// The Source is a database and the Target a project. A database has a value for everything, and a project only says
    /// what matters to it: what it does not say is not different (ADR 0004).
    /// </summary>
    public bool IsTargetProject { get; init; }

    /// <summary>The same context with other Models.</summary>
    public ComparisonContext With(Model source, TargetRenames renames) => new(source, renames, Options, Services) { IsTargetProject = IsTargetProject };

    /// <summary>Whether the options say not to compare a property.</summary>
    public bool IsIgnored(ElementProperty property) => _ignored.Contains(property);
}

/// <summary>Compares one element of the Source with its counterpart, children included.</summary>
/// <remarks><c>ModelComparer</c> of PGDT.Comparison matches the elements of two Models and calls it.</remarks>
public sealed class ElementComparer(ElementKindRegistry kinds, ComparisonContext context)
{
    /// <summary>Compares two top-level elements of the same kind; one can be missing.</summary>
    /// <returns>The Difference, or <see langword="null"/> when there is none.</returns>
    public Difference? Compare(Element? source, Element? target)
    {
        if (source is null || target is null)
        {
            return source is not null ? new(DifferenceKind.Create, source, null, [], [])
                : target is not null ? new(DifferenceKind.Drop, null, target, [], [])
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

        var targetChildren = target.Children.ToDictionary(child => child.Id);
        var children = ImmutableArray.CreateBuilder<Difference>();
        foreach (var child in source.Children)
        {
            if (targetChildren.Remove(child.Id, out var match) || !kinds.Get(child.Id.Kind).IsDecidedElsewhere(child, context))
            {
                Add(Compare(child, match));
            }
        }

        foreach (var child in targetChildren.Values.Where(child => !kinds.Get(child.Id.Kind).IsDecidedElsewhere(child, context)))
        {
            Add(Compare(null, child));
        }

        var difference = new Difference(DifferenceKind.Alter, source, target, properties, [.. children.OrderBy(child => child.Id)])
        {
            RenamedFrom = context.Renames.FindOldName(target.Id),
            RenamedParts = [.. context.Renames.PartsOf(target.Id, kinds)],
        };
        return properties.IsEmpty && children.Count == 0 && !difference.HasRenames ? null : difference;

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
        if (property.Comparison == PropertyComparison.NotCompared || context.IsIgnored(property))
        {
            return null;
        }

        var sourceValue = source.ValueOf(property);
        var targetValue = target.ValueOf(property);
        var result = (part as IPropertyComparer)?.Compare(property, source, target, context)
            ?? Compare(property, sourceValue, targetValue);
        return result == ComparisonResult.Equal
            ? null
            : new(property, sourceValue, targetValue, result == ComparisonResult.Unverifiable);
    }

    private ComparisonResult Compare(ElementProperty property, PropertyValue? source, PropertyValue? target)
    {
        var areEqual = Equals(source, target)
            || (property.Absence == PropertyAbsence.Unmanaged && (source is null || (target is null && context.IsTargetProject)))
            || (property.Comparison, source, target) switch
            {
                (PropertyComparison.IgnoreCase, PropertyValue.Text left, PropertyValue.Text right) =>
                    left.Value.Equals(right.Value, StringComparison.OrdinalIgnoreCase),
                (PropertyComparison.UnorderedSet, PropertyValue.List left, PropertyValue.List right) =>
                    left.Items.ToHashSet().SetEquals(right.Items),
                _ => false,
            };

        // A present and a missing expression are different.
        return areEqual ? ComparisonResult.Equal
            : source is null || target is null ? ComparisonResult.Different
            : context.Services.Find<PropertyNormalizers>()?.Find(property)?.Compare(source, target)
                ?? (property.Comparison == PropertyComparison.Expression ? ComparisonResult.Unverifiable : ComparisonResult.Different);
    }
}
