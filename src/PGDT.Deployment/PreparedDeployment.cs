using System.Collections.Immutable;
using Npgsql;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;

namespace PGDT.Deployment;

/// <summary>Everything that is known before a deployment runs. All entry points start here.</summary>
/// <param name="Plan">What to do.</param>
/// <param name="Checks">What the preflight checks found.</param>
/// <param name="Script">How, or <see langword="null"/> when something is wrong.</param>
/// <param name="Diagnostics">Everything that is wrong or dangerous.</param>
public sealed record PreparedDeployment(
    DeploymentPlan Plan, ImmutableArray<PreflightResult> Checks, DeploymentScript? Script, ImmutableArray<Diagnostic> Diagnostics)
{
    /// <summary>Whether the only thing in the way is data that would be destroyed.</summary>
    public bool IsBlockedByDataLoss
    {
        get
        {
            var errors = Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();
            return errors.Count > 0 && errors.TrueForAll(diagnostic => diagnostic.Descriptor == DeploymentPlan.DataLoss);
        }
    }

    /// <summary>Plans a deployment, checks it, and writes its script.</summary>
    /// <param name="kinds">The element kinds of both sides.</param>
    /// <param name="comparison">What to deploy.</param>
    /// <param name="content">What the script needs besides it.</param>
    /// <param name="catalog">The English texts of the script.</param>
    /// <param name="connection">An open connection to the Target, or <see langword="null"/> when it is not a database.</param>
    /// <param name="isPublish">Whether the script is about to run.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <exception cref="NpgsqlException">The server failed.</exception>
    public static async Task<PreparedDeployment> CreateAsync(
        ElementKindRegistry kinds, ModelComparison comparison, ScriptContent content, IMessageCatalog catalog, NpgsqlConnection? connection, bool isPublish,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var plan = DeploymentPlanner.Plan(kinds, comparison, content.Target.PostgresVersion, content.Source.PostgresVersion);
        var checks = await Preflight.RunAsync(Preflight.Checks, new(kinds, plan, connection, !content.PreDeploymentScripts.IsEmpty) { References = content.Source.References }, isPublish, cancellationToken);
        var diagnostics = new DiagnosticBag();
        diagnostics.AddRange(plan.Diagnostics);
        diagnostics.AddRange(checks.SelectMany(check => check.Diagnostics));
        var script = plan.HasErrors ? null : DeploymentScript.Create(plan, content, catalog, diagnostics);

        // The error says the same as the warning, and more.
        var found = diagnostics.ToImmutable();
        return new(plan, checks, script, found.Any(diagnostic => diagnostic.Descriptor == DeploymentPlan.DataLoss)
            ? found.RemoveAll(diagnostic => diagnostic.Descriptor == DeploymentPlan.PossibleDataLoss)
            : found);
    }
}
