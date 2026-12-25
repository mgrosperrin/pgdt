using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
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

    /// <summary>
    /// Why the element is dropped and created again although it could stay: something that it needs is. Set by the
    /// planner, <see langword="null"/> after a comparison.
    /// </summary>
    public Message? Recreation { get; init; }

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

/// <summary>What can go wrong when a Difference is deployed.</summary>
public enum RiskKind
{
    /// <summary>Stored data can disappear.</summary>
    DataLoss,

    /// <summary>The server can refuse it, depending on who asks.</summary>
    Privileges,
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
    private readonly Dictionary<ElementId, ElementId> _newIds = [];
    private readonly HashSet<ElementProperty> _ignored;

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
        _ignored = [.. Options.IgnoredProperties];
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
    /// The Source is a database and the Target a project. A database has a value for everything, and a project only says
    /// what matters to it: what it does not say is not different (ADR 0004).
    /// </summary>
    public bool IsTargetProject { get; init; }

    /// <summary>
    /// The id that an element of the Target has in the Source: the same unless it, or what contains it, is renamed.
    /// </summary>
    public ElementId ToSource(ElementId targetId) => _newIds.GetValueOrDefault(targetId, targetId);

    /// <summary>Whether the options say not to compare a property.</summary>
    internal bool IsIgnored(ElementProperty property) => _ignored.Contains(property);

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
/// <remarks><c>ModelComparer</c> of PGDT.Comparison matches the elements of two Models and calls it.</remarks>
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
        if (property.Comparison == PropertyComparison.NotCompared || context.IsIgnored(property))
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
