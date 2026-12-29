using System.Collections.Immutable;
using PGDT.Core.Messages;

namespace PGDT.Core.Modeling;

/// <summary>How two values of a property are compared.</summary>
public enum PropertyComparison
{
    /// <summary>Equal character by character. Lists have the same items in the same order.</summary>
    Exact,

    /// <summary>Texts equal without regard to case.</summary>
    IgnoreCase,

    /// <summary>Lists with the same items in any order.</summary>
    UnorderedSet,

    /// <summary>SQL that means the same. When this cannot be decided, the result is Unverifiable.</summary>
    Expression,

    /// <summary>Texts that are names of types, with their aliases: <c>int4</c> is <c>integer</c>.</summary>
    TypeName,

    /// <summary>Never compared: the property is kept as information.</summary>
    NotCompared,
}

/// <summary>What it means when the Source does not have the property.</summary>
public enum PropertyAbsence
{
    /// <summary>The Target must not have it either.</summary>
    Managed,

    /// <summary>
    /// The project says nothing about it: whatever the Target has is right (ADR 0004). In a map, this is about each entry.
    /// </summary>
    Unmanaged,
}

/// <summary>Describes one property of an element kind.</summary>
/// <remarks>
/// A property that has its default value is not stored: the absence of a value and the default must be the same thing,
/// or the two sides of a comparison would differ for nothing.
/// </remarks>
public abstract class ElementProperty
{
    private protected ElementProperty(string name, Message displayName, PropertyComparison comparison, PropertyAbsence absence)
    {
        if (string.IsNullOrEmpty(name) || !char.IsAsciiLetterLower(name[0]) || !name.All(char.IsAsciiLetterOrDigit))
        {
            throw new ArgumentException($"A property name is in camelCase: {name}", nameof(name));
        }

        Name = name;
        DisplayName = displayName;
        Comparison = comparison;
        Absence = absence;
    }

    /// <summary>The name in JSON, in camelCase. It is stable: Packages store it.</summary>
    public string Name { get; }

    /// <summary>The name for people, such as "owner".</summary>
    public Message DisplayName { get; }

    /// <summary>How two values are compared.</summary>
    public PropertyComparison Comparison { get; }

    /// <summary>What it means when the Source does not have the property.</summary>
    public PropertyAbsence Absence { get; }

    /// <summary>
    /// The comment of any element. It is not one of the values of an element (<see cref="Element.Comment"/>), but is
    /// compared like one.
    /// </summary>
    public static ElementProperty<string?> Comment { get; } = Text("comment", CoreMessages.PropertyComment());

    /// <summary>A true or false property; false is the default and is not stored.</summary>
    public static ElementProperty<bool> Flag(
        string name, Message displayName, PropertyComparison comparison = PropertyComparison.Exact, PropertyAbsence absence = PropertyAbsence.Managed) =>
        new(name, displayName, comparison, absence, value => value ? new PropertyValue.Flag(true) : null,
            value => value is PropertyValue.Flag { Value: true });

    /// <summary>A whole number.</summary>
    public static ElementProperty<long?> Number(
        string name, Message displayName, PropertyComparison comparison = PropertyComparison.Exact, PropertyAbsence absence = PropertyAbsence.Managed) =>
        new(name, displayName, comparison, absence, value => value is null ? null : new PropertyValue.Number(value.Value),
            value => (value as PropertyValue.Number)?.Value);

    /// <summary>A text.</summary>
    public static ElementProperty<string?> Text(
        string name, Message displayName, PropertyComparison comparison = PropertyComparison.Exact, PropertyAbsence absence = PropertyAbsence.Managed) =>
        new(name, displayName, comparison, absence, value => value is null ? null : new PropertyValue.Text(value),
            value => (value as PropertyValue.Text)?.Value);

    /// <summary>An SQL expression or query.</summary>
    public static ElementProperty<string?> Sql(string name, Message displayName, PropertyComparison comparison = PropertyComparison.Expression) =>
        new(name, displayName, comparison, PropertyAbsence.Managed, value => value is null ? null : new PropertyValue.Sql(value),
            value => (value as PropertyValue.Sql)?.Value);

    /// <summary>Another element.</summary>
    public static ElementProperty<ElementId?> Reference(
        string name, Message displayName, PropertyComparison comparison = PropertyComparison.Exact, PropertyAbsence absence = PropertyAbsence.Managed) =>
        new(name, displayName, comparison, absence, value => value is null ? null : new PropertyValue.Reference(value),
            value => (value as PropertyValue.Reference)?.Value);

    /// <summary>Several values; an empty list is the default and is not stored.</summary>
    public static ElementProperty<ImmutableArray<PropertyValue>> List(
        string name, Message displayName, PropertyComparison comparison = PropertyComparison.Exact, PropertyAbsence absence = PropertyAbsence.Managed) =>
        new(name, displayName, comparison, absence, value => value.IsDefaultOrEmpty ? null : new PropertyValue.List(value),
            value => value is PropertyValue.List list ? list.Items : []);

    /// <summary>Several texts; an empty list is the default and is not stored.</summary>
    public static ElementProperty<ImmutableArray<string>> TextList(
        string name, Message displayName, PropertyComparison comparison = PropertyComparison.Exact, PropertyAbsence absence = PropertyAbsence.Managed) =>
        new(name, displayName, comparison, absence,
            value => value.IsDefaultOrEmpty ? null : new PropertyValue.List([.. value.Select(text => new PropertyValue.Text(text))]),
            value => value is PropertyValue.List list ? [.. list.Items.Select(item => ((PropertyValue.Text)item).Value)] : []);

    /// <summary>A list of references to other elements, in an order that counts unless <paramref name="comparison"/> says otherwise.</summary>
    public static ElementProperty<ImmutableArray<ElementId>> ReferenceList(
        string name, Message displayName, PropertyComparison comparison = PropertyComparison.Exact, PropertyAbsence absence = PropertyAbsence.Managed) =>
        new(name, displayName, comparison, absence,
            value => value.IsDefaultOrEmpty ? null : new PropertyValue.List([.. value.Select(id => new PropertyValue.Reference(id))]),
            value => value is PropertyValue.List list ? [.. list.Items.Select(item => ((PropertyValue.Reference)item).Value)] : []);

    /// <summary>Named values; an empty map is the default and is not stored.</summary>
    public static ElementProperty<ImmutableSortedDictionary<string, PropertyValue>> Map(
        string name, Message displayName, PropertyComparison comparison = PropertyComparison.Exact, PropertyAbsence absence = PropertyAbsence.Managed) =>
        new(name, displayName, comparison, absence, value => value is null or { Count: 0 } ? null : new PropertyValue.Map(value),
            value => value is PropertyValue.Map map ? map.Entries : ImmutableSortedDictionary.Create<string, PropertyValue>(StringComparer.Ordinal));

    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>Describes one property of an element kind, and converts its values.</summary>
public sealed class ElementProperty<T> : ElementProperty
{
    private readonly Func<T, PropertyValue?> _toValue;
    private readonly Func<PropertyValue?, T> _fromValue;

    internal ElementProperty(
        string name,
        Message displayName,
        PropertyComparison comparison,
        PropertyAbsence absence,
        Func<T, PropertyValue?> toValue,
        Func<PropertyValue?, T> fromValue)
        : base(name, displayName, comparison, absence)
    {
        _toValue = toValue;
        _fromValue = fromValue;
    }

    /// <summary>The value to store, or <see langword="null"/> for the default.</summary>
    public PropertyValue? ToValue(T value) => _toValue(value);

    /// <summary>The typed value; the default when nothing is stored.</summary>
    public T FromValue(PropertyValue? value) => _fromValue(value);
}
