using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace PGDT.Core.Diagnostics;

/// <summary>Collects Diagnostics. Safe to use from several threads.</summary>
public sealed class DiagnosticBag
{
    private readonly ConcurrentBag<Diagnostic> _diagnostics = [];

    /// <summary>Adds a Diagnostic.</summary>
    public void Add(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        _diagnostics.Add(diagnostic);
    }

    /// <summary>Adds several Diagnostics.</summary>
    public void AddRange(IEnumerable<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        foreach (var diagnostic in diagnostics)
        {
            Add(diagnostic);
        }
    }

    /// <summary>
    /// The Diagnostics without duplicates, in an order that does not depend on when they were added, after the
    /// project's severity settings.
    /// </summary>
    public ImmutableArray<Diagnostic> ToImmutable(DiagnosticOptions? options = null) =>
    [
        .. _diagnostics.Select((options ?? DiagnosticOptions.Default).Apply).OfType<Diagnostic>().Distinct().Order(),
    ];
}
