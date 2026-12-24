using System.Globalization;

namespace PGDT.Text;

/// <summary>
/// A position as a line and a character in that line, both starting at zero. Characters are UTF-16 code units, as in
/// the Language Server Protocol. Text shown to people starts at one: add one when formatting.
/// </summary>
public readonly record struct LinePosition(int Line, int Character) : IComparable<LinePosition>
{
    /// <summary>Orders by line, then by character.</summary>
    public int CompareTo(LinePosition other) =>
        Line != other.Line ? Line.CompareTo(other.Line) : Character.CompareTo(other.Character);

    /// <summary>Whether the left position comes first.</summary>
    public static bool operator <(LinePosition left, LinePosition right) => left.CompareTo(right) < 0;

    /// <summary>Whether the left position comes first, or is the same.</summary>
    public static bool operator <=(LinePosition left, LinePosition right) => left.CompareTo(right) <= 0;

    /// <summary>Whether the left position comes last.</summary>
    public static bool operator >(LinePosition left, LinePosition right) => left.CompareTo(right) > 0;

    /// <summary>Whether the left position comes last, or is the same.</summary>
    public static bool operator >=(LinePosition left, LinePosition right) => left.CompareTo(right) >= 0;

    /// <summary>The zero-based position, for debugging.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Line}:{Character}");
}

/// <summary>A range between two positions; the end is exclusive.</summary>
public readonly record struct LinePositionSpan(LinePosition Start, LinePosition End)
{
    /// <summary>The zero-based range, for debugging.</summary>
    public override string ToString() => $"{Start}-{End}";
}
