using System.Collections.Immutable;

namespace PGDT.Core.Diagnostics;

/// <summary>What the project changes about the severity of Diagnostics, with the names MSBuild uses.</summary>
public sealed record DiagnosticOptions
{
    /// <summary>No change.</summary>
    public static DiagnosticOptions Default { get; } = new();

    /// <summary>Whether every warning is an error.</summary>
    public bool TreatWarningsAsErrors { get; init; }

    /// <summary>The codes of the warnings that are errors.</summary>
    public ImmutableHashSet<string> WarningsAsErrors { get; init; } = [];

    /// <summary>The codes of the warnings and information to hide. An error is never hidden.</summary>
    public ImmutableHashSet<string> NoWarn { get; init; } = [];

    /// <summary>The Diagnostic with its final severity, or <see langword="null"/> when it is hidden.</summary>
    public Diagnostic? Apply(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        if (diagnostic.Severity == DiagnosticSeverity.Error)
        {
            return diagnostic;
        }

        if (NoWarn.Contains(diagnostic.Code))
        {
            return null;
        }

        return diagnostic.Severity == DiagnosticSeverity.Warning
            && (TreatWarningsAsErrors || WarningsAsErrors.Contains(diagnostic.Code))
                ? diagnostic with { Severity = DiagnosticSeverity.Error }
                : diagnostic;
    }
}
