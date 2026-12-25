using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace PGDT.Core.Modeling;

/// <summary>
/// A name with its qualifiers, outermost first: <c>app.orders</c>, or <c>app.orders.id</c> for a column.
/// </summary>
/// <remarks>
/// The parts are as the server stores them, without quotes. What they mean depends on the element kind: a schema has
/// one part, a table two, a column three.
/// </remarks>
public sealed class QualifiedName : IEquatable<QualifiedName>, IComparable<QualifiedName>
{
    private int _hash;

    /// <summary>Creates a name from its parts.</summary>
    public QualifiedName(params ImmutableArray<string> parts)
    {
        if (parts.IsDefaultOrEmpty || !parts.All(SqlIdentifier.IsValid))
        {
            throw new ArgumentException("A name has at least one part, and no part is empty.", nameof(parts));
        }

        Parts = parts;
    }

    /// <summary>The parts, outermost first.</summary>
    public ImmutableArray<string> Parts { get; }

    /// <summary>The last part.</summary>
    public string Name => Parts[^1];

    /// <summary>The name without its last part, or <see langword="null"/>.</summary>
    public QualifiedName? Qualifier => Parts.Length == 1 ? null : new(Parts[..^1]);

    /// <summary>This name, qualifying another one.</summary>
    public QualifiedName Append(string name) => new(Parts.Add(name));

    /// <summary>The name for generated SQL: every part in quotes.</summary>
    public string ToSql() => string.Join('.', Parts.Select(SqlIdentifier.Quote));

    /// <summary>The name for people, with quotes where they are needed. <see cref="Parse"/> reads it back.</summary>
    public override string ToString() => string.Join('.', Parts.Select(SqlIdentifier.ToDisplay));

    /// <summary>Reads a name as SQL does: parts without quotes are folded to lower case.</summary>
    /// <exception cref="FormatException">The text is not a name.</exception>
    public static QualifiedName Parse(string text) =>
        TryParse(text, out var name) ? name : throw new FormatException($"Not a qualified name: {text}");

    /// <summary>Reads a name as SQL does: parts without quotes are folded to lower case.</summary>
    public static bool TryParse(string text, [NotNullWhen(true)] out QualifiedName? name)
    {
        ArgumentNullException.ThrowIfNull(text);
        var position = 0;
        name = TryRead(text, ref position, out var read) && position == text.Length ? read : null;
        return name is not null;
    }

    internal static bool TryRead(string text, ref int position, [NotNullWhen(true)] out QualifiedName? name)
    {
        var parts = ImmutableArray.CreateBuilder<string>();
        name = null;
        do
        {
            position += parts.Count > 0 ? 1 : 0;
            if (!SqlIdentifier.TryRead(text, ref position, out var part))
            {
                return false;
            }

            parts.Add(part);
        }
        while (position < text.Length && text[position] == '.');

        name = new(parts.ToImmutable());
        return true;
    }

    /// <inheritdoc />
    public bool Equals(QualifiedName? other) =>
        other is not null && Parts.AsSpan().SequenceEqual(other.Parts.AsSpan(), StringComparer.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as QualifiedName);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        if (_hash != 0)
        {
            return _hash;
        }

        var hash = new HashCode();
        foreach (var part in Parts)
        {
            hash.Add(part, StringComparer.Ordinal);
        }

        return _hash = hash.ToHashCode();
    }

    /// <summary>Orders part by part, by character code.</summary>
    public int CompareTo(QualifiedName? other) => other is null
        ? 1
        : Parts.AsSpan().SequenceCompareTo(other.Parts.AsSpan(), StringComparer.Ordinal);

    /// <summary>Whether the names are the same.</summary>
    public static bool operator ==(QualifiedName? left, QualifiedName? right) => Equals(left, right);

    /// <summary>Whether the names differ.</summary>
    public static bool operator !=(QualifiedName? left, QualifiedName? right) => !Equals(left, right);

    /// <summary>Whether the left name comes first.</summary>
    public static bool operator <(QualifiedName? left, QualifiedName? right) => Comparer<QualifiedName>.Default.Compare(left, right) < 0;

    /// <summary>Whether the left name comes first, or is the same.</summary>
    public static bool operator <=(QualifiedName? left, QualifiedName? right) => Comparer<QualifiedName>.Default.Compare(left, right) <= 0;

    /// <summary>Whether the left name comes last.</summary>
    public static bool operator >(QualifiedName? left, QualifiedName? right) => right < left;

    /// <summary>Whether the left name comes last, or is the same.</summary>
    public static bool operator >=(QualifiedName? left, QualifiedName? right) => right <= left;
}
