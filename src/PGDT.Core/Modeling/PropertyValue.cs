using System.Collections.Immutable;

namespace PGDT.Core.Modeling;

/// <summary>
/// The value of a property. The set of value types is closed, so that any Model can be compared, written and read
/// without knowing the element kinds.
/// </summary>
public abstract class PropertyValue : IEquatable<PropertyValue>
{
    private PropertyValue()
    {
    }

    /// <inheritdoc />
    public abstract bool Equals(PropertyValue? other);

    /// <inheritdoc />
    public sealed override bool Equals(object? obj) => Equals(obj as PropertyValue);

    /// <inheritdoc />
    public abstract override int GetHashCode();

    /// <summary>True or false.</summary>
    public sealed class Flag(bool value) : PropertyValue
    {
        /// <summary>The value.</summary>
        public bool Value { get; } = value;

        /// <inheritdoc />
        public override bool Equals(PropertyValue? other) => other is Flag flag && flag.Value == Value;

        /// <inheritdoc />
        public override int GetHashCode() => Value.GetHashCode();

        /// <inheritdoc />
        public override string ToString() => Value ? "true" : "false";
    }

    /// <summary>A whole number.</summary>
    public sealed class Number(long value) : PropertyValue
    {
        /// <summary>The value.</summary>
        public long Value { get; } = value;

        /// <inheritdoc />
        public override bool Equals(PropertyValue? other) => other is Number number && number.Value == Value;

        /// <inheritdoc />
        public override int GetHashCode() => Value.GetHashCode();

        /// <inheritdoc />
        public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Text: a name, a keyword, the body of a routine.</summary>
    public sealed class Text(string value) : PropertyValue
    {
        /// <summary>The value.</summary>
        public string Value { get; } = value;

        /// <inheritdoc />
        public override bool Equals(PropertyValue? other) => other is Text text && text.Value == Value;

        /// <inheritdoc />
        public override int GetHashCode() => Value.GetHashCode(StringComparison.Ordinal);

        /// <inheritdoc />
        public override string ToString() => Value;
    }

    /// <summary>An SQL expression or query, which can be written in several ways that mean the same.</summary>
    public sealed class Sql(string value) : PropertyValue
    {
        /// <summary>The SQL.</summary>
        public string Value { get; } = value;

        /// <inheritdoc />
        public override bool Equals(PropertyValue? other) => other is Sql sql && sql.Value == Value;

        /// <inheritdoc />
        public override int GetHashCode() => Value.GetHashCode(StringComparison.Ordinal);

        /// <inheritdoc />
        public override string ToString() => Value;
    }

    /// <summary>Another element.</summary>
    public sealed class Reference(ElementId value) : PropertyValue
    {
        /// <summary>The id of the element.</summary>
        public ElementId Value { get; } = value;

        /// <inheritdoc />
        public override bool Equals(PropertyValue? other) => other is Reference reference && reference.Value.Equals(Value);

        /// <inheritdoc />
        public override int GetHashCode() => Value.GetHashCode();

        /// <inheritdoc />
        public override string ToString() => Value.ToDisplay();
    }

    /// <summary>Several values, in order.</summary>
    public sealed class List(ImmutableArray<PropertyValue> items) : PropertyValue
    {
        /// <summary>The values.</summary>
        public ImmutableArray<PropertyValue> Items { get; } = items.IsDefault ? [] : items;

        /// <inheritdoc />
        public override bool Equals(PropertyValue? other) =>
            other is List list && Items.AsSpan().SequenceEqual(list.Items.AsSpan());

        /// <inheritdoc />
        public override int GetHashCode() => Items.Aggregate(Items.Length, HashCode.Combine);

        /// <inheritdoc />
        public override string ToString() => string.Join(", ", Items);
    }

    /// <summary>Named values, such as storage parameters or the parts of an index column. Sorted by name.</summary>
    public sealed class Map : PropertyValue
    {
        /// <summary>Creates a map.</summary>
        public Map(IEnumerable<KeyValuePair<string, PropertyValue>> entries)
        {
            Entries = entries.ToImmutableSortedDictionary(StringComparer.Ordinal);
            if (Entries.Keys.Any(key => key.StartsWith('$')))
            {
                throw new ArgumentException("A name that starts with $ is reserved for the JSON form.", nameof(entries));
            }
        }

        /// <summary>The values by name.</summary>
        public ImmutableSortedDictionary<string, PropertyValue> Entries { get; }

        /// <inheritdoc />
        public override bool Equals(PropertyValue? other) => other is Map map && Entries.SequenceEqual(map.Entries);

        /// <inheritdoc />
        public override int GetHashCode() => Entries.Aggregate(Entries.Count, (hash, entry) =>
            HashCode.Combine(hash, entry.Key.GetHashCode(StringComparison.Ordinal), entry.Value));

        /// <inheritdoc />
        public override string ToString() => string.Join(", ", Entries.Select(entry => $"{entry.Key} = {entry.Value}"));
    }
}
