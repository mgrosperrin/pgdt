using System.Diagnostics.CodeAnalysis;

namespace PGDT.Core.Modeling;

/// <summary>
/// What identifies an Element: its kind, its name and, for kinds that allow several elements of the same name, a
/// signature such as the input argument types of a routine.
/// </summary>
/// <remarks>
/// <para>The text form is <c>kind:name</c> or <c>kind:name(signature)</c>, for example <c>table:app.orders</c>,
/// <c>column:app.orders.id</c> and <c>function:app.add(integer, integer)</c>. It is stable: Packages, refactorlogs and
/// JSON outputs store it.</para>
/// <para>Two ids are equal when their parts are, character by character. The kind must therefore write a signature in
/// one canonical way.</para>
/// </remarks>
public sealed class ElementId : IEquatable<ElementId>, IComparable<ElementId>
{
    private int _hash;

    /// <summary>Creates an id.</summary>
    /// <param name="kind">The id of the element kind: lower-case letters, digits and hyphens.</param>
    /// <param name="name">The name, with its schema or its parent.</param>
    /// <param name="signature">Tells apart elements with the same name; empty for a routine without arguments.</param>
    public ElementId(string kind, QualifiedName name, string? signature = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!IsKindId(kind))
        {
            throw new ArgumentException($"Not an element kind id: {kind}", nameof(kind));
        }

        Kind = kind;
        Name = name;
        Signature = signature;
    }

    /// <summary>The id of the element kind.</summary>
    public string Kind { get; }

    /// <summary>The name, with its schema or its parent.</summary>
    public QualifiedName Name { get; }

    /// <summary>What tells apart elements with the same name, or <see langword="null"/>.</summary>
    public string? Signature { get; }

    /// <summary>The text form, which <see cref="Parse"/> reads back.</summary>
    public override string ToString() => Signature is null ? $"{Kind}:{Name}" : $"{Kind}:{Name}({Signature})";

    /// <summary>The name for people, with the signature and without the kind.</summary>
    public string ToDisplay() => Signature is null ? Name.ToString() : $"{Name}({Signature})";

    /// <summary>Reads the text form of an id.</summary>
    /// <exception cref="FormatException">The text is not an id.</exception>
    public static ElementId Parse(string text) =>
        TryParse(text, out var id) ? id : throw new FormatException($"Not an element id: {text}");

    /// <summary>Reads the text form of an id.</summary>
    public static bool TryParse(string text, [NotNullWhen(true)] out ElementId? id)
    {
        ArgumentNullException.ThrowIfNull(text);
        id = null;
        var position = text.IndexOf(':', StringComparison.Ordinal) + 1;
        if (position == 0 || !IsKindId(text[..(position - 1)]))
        {
            return false;
        }

        var kind = text[..(position - 1)];
        if (!QualifiedName.TryRead(text, ref position, out var name))
        {
            return false;
        }

        if (position == text.Length)
        {
            id = new(kind, name);
        }
        else if (text[position] == '(' && text[^1] == ')')
        {
            id = new(kind, name, text[(position + 1)..^1]);
        }

        return id is not null;
    }

    internal static bool IsKindId(string? kind) =>
        !string.IsNullOrEmpty(kind)
        && kind.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-');

    /// <summary>The id of the same part when what contains it gets another name.</summary>
    /// <param name="parent">The id of what contains it.</param>
    /// <param name="newParent">Its new id.</param>
    public ElementId Rebase(ElementId parent, ElementId newParent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(newParent);
        return parent.Name.Equals(newParent.Name)
            ? this
            : new(Kind, new([.. newParent.Name.Parts, .. Name.Parts.Skip(parent.Name.Parts.Length)]), Signature);
    }

    /// <inheritdoc />
    public bool Equals(ElementId? other) => ReferenceEquals(this, other)
        || (other is not null && Kind == other.Kind && Name.Equals(other.Name) && Signature == other.Signature);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as ElementId);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        // Ids are the keys of everything, and never change.
        if (_hash == 0)
        {
            _hash = HashCode.Combine(Kind, Name, Signature);
        }

        return _hash;
    }

    /// <summary>Orders by kind, then by name, then by signature, by character code.</summary>
    public int CompareTo(ElementId? other)
    {
        if (other is null)
        {
            return 1;
        }

        var order = string.CompareOrdinal(Kind, other.Kind);
        order = order != 0 ? order : Name.CompareTo(other.Name);
        return order != 0 ? order : string.CompareOrdinal(Signature, other.Signature);
    }

    /// <summary>Whether the ids are the same.</summary>
    public static bool operator ==(ElementId? left, ElementId? right) => Equals(left, right);

    /// <summary>Whether the ids differ.</summary>
    public static bool operator !=(ElementId? left, ElementId? right) => !Equals(left, right);

    /// <summary>Whether the left id comes first.</summary>
    public static bool operator <(ElementId? left, ElementId? right) => Comparer<ElementId>.Default.Compare(left, right) < 0;

    /// <summary>Whether the left id comes first, or is the same.</summary>
    public static bool operator <=(ElementId? left, ElementId? right) => Comparer<ElementId>.Default.Compare(left, right) <= 0;

    /// <summary>Whether the left id comes last.</summary>
    public static bool operator >(ElementId? left, ElementId? right) => right < left;

    /// <summary>Whether the left id comes last, or is the same.</summary>
    public static bool operator >=(ElementId? left, ElementId? right) => right <= left;
}
