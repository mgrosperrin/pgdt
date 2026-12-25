using System.Collections.Immutable;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;

namespace PGDT.Deployment;

/// <summary>What to do, in order, to give a Target the structure of a Source.</summary>
/// <param name="Operations">The steps.</param>
/// <param name="Kept">What only the Target has, and that the options say not to drop.</param>
/// <param name="Comparison">Where the plan comes from.</param>
/// <param name="Diagnostics">What is wrong or dangerous. After an error, nothing must run.</param>
public sealed record DeploymentPlan(
    ImmutableArray<Operation> Operations,
    ImmutableArray<ReportedDifference> Kept,
    ModelComparison Comparison,
    ImmutableArray<Diagnostic> Diagnostics)
{
    /// <summary>PGDT4001: stored data can be destroyed.</summary>
    public static readonly DiagnosticDescriptor PossibleDataLoss = new("PGDT4001", DiagnosticSeverity.Warning);

    /// <summary>PGDT4002: stored data would be destroyed.</summary>
    public static readonly DiagnosticDescriptor DataLoss = new("PGDT4002", DiagnosticSeverity.Error);

    /// <summary>PGDT4003: something that stays needs something that has to go.</summary>
    public static readonly DiagnosticDescriptor StillNeeded = new("PGDT4003", DiagnosticSeverity.Error);

    /// <summary>PGDT4004: no order works.</summary>
    public static readonly DiagnosticDescriptor NoOrder = new("PGDT4004", DiagnosticSeverity.Error);

    /// <summary>PGDT4005: the name belongs to something that stays.</summary>
    public static readonly DiagnosticDescriptor NameTaken = new("PGDT4005", DiagnosticSeverity.Error);

    /// <summary>PGDT4006: the user wants no doubt.</summary>
    public static readonly DiagnosticDescriptor UnverifiableNotAllowed = new("PGDT4006", DiagnosticSeverity.Error);

    /// <summary>PGDT4007: the Target is older than what the project is for.</summary>
    public static readonly DiagnosticDescriptor OlderServer = new("PGDT4007", DiagnosticSeverity.Warning);

    /// <summary>The number of operations that come before everything, the scripts of the project included, and are committed.</summary>
    public int FirstCount => Operations.TakeWhile(operation => operation.Phase == OperationPhase.First).Count();

    /// <summary>The operations that come next, and give everything its new name. The rest of the plan only knows these names.</summary>
    public ImmutableArray<Operation> Renames => [.. Operations.Skip(FirstCount).TakeWhile(operation => operation.Phase == OperationPhase.Rename)];

    /// <summary>Whether something makes the plan impossible.</summary>
    public bool HasErrors => Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
}
