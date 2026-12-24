using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;

namespace PGDT.Comparison;

/// <summary>A Difference, with what people and programs need to choose it.</summary>
/// <param name="Id">
/// Stable: the same change has the same id in another run, on another machine and with another order of the elements.
/// </param>
/// <param name="Difference">What to do.</param>
/// <param name="Description">What it is, for people.</param>
/// <param name="Risks">What can go wrong, without the risks of the children.</param>
/// <param name="Children">The Differences of the children.</param>
public sealed record ReportedDifference(
    string Id, Difference Difference, Message Description, ImmutableArray<DifferenceRisk> Risks, ImmutableArray<ReportedDifference> Children);

/// <summary>An element that a Package referenced by one side provides. Nothing deploys it (ADR 0011).</summary>
/// <param name="Element">The element, from the Source when it has it.</param>
/// <param name="Package">The name of this Package.</param>
/// <param name="Target">What the Target has, or <see langword="null"/> when one side does not have the element.</param>
/// <param name="Difference">How it differs, or <see langword="null"/> when it does not or is missing.</param>
/// <param name="Description">What it is, for people.</param>
public sealed record ProvidedElement(Element Element, string Package, Element? Target, Difference? Difference, Message Description)
{
    /// <summary>Whether it is the Source that does not have it.</summary>
    public bool IsMissingFromSource { get; init; }
}

/// <summary>A property that may be the same on both sides, or not.</summary>
/// <param name="Element">The element that has it, by its id in the Source.</param>
/// <param name="Property">Its two values.</param>
public sealed record UnverifiableProperty(ElementId Element, PropertyDifference Property);

/// <summary>The result of a comparison. Everything is sorted by id.</summary>
/// <param name="Differences">What would bring the Target in line with the Source.</param>
/// <param name="ProvidedByReference">What referenced Packages provide.</param>
/// <param name="Unverifiable">What nobody can compare. None of it is in <paramref name="Differences"/>.</param>
/// <param name="Context">What the comparison saw; the planner needs it.</param>
public sealed record ModelComparison(
    ImmutableArray<ReportedDifference> Differences,
    ImmutableArray<ProvidedElement> ProvidedByReference,
    ImmutableArray<UnverifiableProperty> Unverifiable,
    ComparisonContext Context)
{
    /// <summary>PGDT5001: nobody can tell whether two values mean the same.</summary>
    public static readonly DiagnosticDescriptor CannotCompare = new("PGDT5001", DiagnosticSeverity.Warning);

    /// <summary>What makes the two sides different, or a deployment wrong, although no Difference shows it.</summary>
    public ImmutableArray<Diagnostic> Problems { get; init; } = [];

    /// <summary>The <see cref="Problems"/>, then one Diagnostic for each unverifiable property.</summary>
    public IEnumerable<Diagnostic> Diagnostics => Problems.Concat(UnverifiableDiagnostics);

    /// <summary>One Diagnostic for each unverifiable property.</summary>
    public IEnumerable<Diagnostic> UnverifiableDiagnostics => Unverifiable.Select(item => new Diagnostic(CannotCompare, null,
        ComparisonMessages.PGDT5001(item.Property.Property.DisplayName, item.Element, item.Property.Source!.ToString()!, item.Property.Target!.ToString()!)));
}
