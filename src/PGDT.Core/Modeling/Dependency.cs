namespace PGDT.Core.Modeling;

/// <summary>What a dependency means.</summary>
public enum DependencyKind
{
    /// <summary>The dependent cannot exist without the other element: a view and its table.</summary>
    Normal,

    /// <summary>
    /// The dependent belongs to the other element and disappears with it: a sequence owned by a column.
    /// </summary>
    Automatic,

    /// <summary>
    /// The dependent mentions the other element but can be created before it, such as a table in a PL/pgSQL body.
    /// It helps to choose an order and to find uses; it never prevents anything.
    /// </summary>
    Soft,
}

/// <summary>One element needs another one.</summary>
/// <param name="Dependent">The element that needs the other.</param>
/// <param name="DependsOn">The element that is needed. It can be absent from the Model, such as a built-in type.</param>
/// <param name="Kind">What the dependency means.</param>
/// <param name="IsBreakable">
/// Whether the dependent can be created first and completed later, as a table whose foreign key is added at the end.
/// </param>
/// <param name="Location">Where the dependent mentions the other element. It does not count in comparisons.</param>
public sealed record Dependency(
    ElementId Dependent,
    ElementId DependsOn,
    DependencyKind Kind = DependencyKind.Normal,
    bool IsBreakable = false,
    SourceLocation? Location = null) : IComparable<Dependency>
{
    /// <inheritdoc />
    public bool Equals(Dependency? other) => other is not null && CompareTo(other) == 0;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Dependent, DependsOn, Kind, IsBreakable);

    /// <summary>Orders by dependent, then by the element it needs, then by kind.</summary>
    public int CompareTo(Dependency? other)
    {
        if (other is null)
        {
            return 1;
        }

        var order = Dependent.CompareTo(other.Dependent);
        order = order != 0 ? order : DependsOn.CompareTo(other.DependsOn);
        order = order != 0 ? order : Kind.CompareTo(other.Kind);
        return order != 0 ? order : IsBreakable.CompareTo(other.IsBreakable);
    }

    /// <summary>Whether the left dependency comes first.</summary>
    public static bool operator <(Dependency left, Dependency right) => left.CompareTo(right) < 0;

    /// <summary>Whether the left dependency comes first, or is the same.</summary>
    public static bool operator <=(Dependency left, Dependency right) => left.CompareTo(right) <= 0;

    /// <summary>Whether the left dependency comes last.</summary>
    public static bool operator >(Dependency left, Dependency right) => left.CompareTo(right) > 0;

    /// <summary>Whether the left dependency comes last, or is the same.</summary>
    public static bool operator >=(Dependency left, Dependency right) => left.CompareTo(right) >= 0;

    /// <inheritdoc />
    public override string ToString() => $"{Dependent} -> {DependsOn}";
}
