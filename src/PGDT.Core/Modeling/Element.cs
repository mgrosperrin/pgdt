using System.Collections.Immutable;

namespace PGDT.Core.Modeling;

/// <summary>What provides an element that the project itself does not define (ADR 0011).</summary>
/// <param name="Kind">The kind of provider.</param>
/// <param name="Name">The name of the Reference or of the Catalog pack.</param>
public sealed record ElementProvider(ElementProviderKind Kind, string Name);

/// <summary>A kind of <see cref="ElementProvider"/>.</summary>
public enum ElementProviderKind
{
    /// <summary>A project or a Package that this project references.</summary>
    Reference,

    /// <summary>A Catalog pack: PostgreSQL itself or an extension.</summary>
    CatalogPack,
}

/// <summary>
/// One database object, or one part of one, as data: an id, properties and children. Immutable;
/// <see cref="ElementBuilder"/> creates one.
/// </summary>
/// <remarks>
/// Two elements are equal when they describe the same thing. Where they were written (<see cref="Origin"/>) and whether
/// the script names them (<see cref="IsNameGenerated"/>) do not count.
/// </remarks>
public sealed class Element : IEquatable<Element>
{
    internal Element(ElementBuilder builder)
    {
        Id = builder.Id;
        Values = builder.Values.ToImmutableSortedDictionary(StringComparer.Ordinal);
        SetNames = [.. builder.SetNames];
        Children = [.. builder.Children.Select(child => child.Build()).OrderBy(child => child.Id)];
        Comment = builder.Comment;
        Origin = builder.Origin;
        IsNameGenerated = builder.IsNameGenerated;
        ImpliedBy = builder.ImpliedBy;
        Provider = builder.Provider;
    }

    /// <summary>What identifies the element.</summary>
    public ElementId Id { get; }

    /// <summary>
    /// The properties that do not have their default value, by name. Read them with <see cref="Get{T}"/>.
    /// </summary>
    public ImmutableSortedDictionary<string, PropertyValue> Values { get; }

    /// <summary>What was given a value, for <see cref="ElementBuilder.Merge"/>. It does not count when elements are compared.</summary>
    internal ImmutableArray<string> SetNames { get; }

    /// <summary>
    /// The parts of the element, sorted by id whatever the order of the script. When a position matters, as for
    /// columns, it is a property.
    /// </summary>
    public ImmutableArray<Element> Children { get; }

    /// <summary>The text of <c>COMMENT ON</c>, or <see langword="null"/>.</summary>
    public string? Comment { get; }

    /// <summary>Where the element is defined, or <see langword="null"/> when it was read from a database.</summary>
    public SourceLocation? Origin { get; }

    /// <summary>
    /// Whether the script does not name the element, so that PostgreSQL chooses the name. Not part of the JSON form.
    /// </summary>
    public bool IsNameGenerated { get; }

    /// <summary>
    /// The element whose creation also creates this one, such as a table for its row type. An implicit element is
    /// never created, altered or dropped by itself.
    /// </summary>
    public ElementId? ImpliedBy { get; }

    /// <summary>What provides the element when the project does not define it. It is never deployed.</summary>
    public ElementProvider? Provider { get; }

    /// <summary>Whether a deployment creates the element by itself.</summary>
    public bool IsDeployed => ImpliedBy is null && Provider is null;

    /// <summary>The value of a property.</summary>
    public T Get<T>(ElementProperty<T> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return property.FromValue(Values.GetValueOrDefault(property.Name));
    }

    /// <summary>The value to compare for a property, or <see langword="null"/> for the default.</summary>
    internal PropertyValue? ValueOf(ElementProperty property) => ReferenceEquals(property, ElementProperty.Comment)
        ? ElementProperty.Comment.ToValue(Comment)
        : Values.GetValueOrDefault(property.Name);

    /// <summary>The element and everything below it.</summary>
    public IEnumerable<Element> SelfAndDescendants() => Children.SelectMany(child => child.SelfAndDescendants()).Prepend(this);

    /// <summary>A builder that starts with the content of this element.</summary>
    public ElementBuilder ToBuilder() => new(this);

    /// <inheritdoc />
    public bool Equals(Element? other) => ReferenceEquals(this, other)
        || (other is not null
            && Id.Equals(other.Id)
            && Comment == other.Comment
            && Equals(ImpliedBy, other.ImpliedBy)
            && Equals(Provider, other.Provider)
            && Values.SequenceEqual(other.Values)
            && Children.AsSpan().SequenceEqual(other.Children.AsSpan()));

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as Element);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, Comment, Values.Count, Children.Length);

    /// <inheritdoc />
    public override string ToString() => Id.ToString();
}
