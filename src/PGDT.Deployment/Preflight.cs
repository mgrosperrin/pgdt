using System.Collections.Immutable;
using System.Globalization;
using Npgsql;
using NpgsqlTypes;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;

namespace PGDT.Deployment;

/// <summary>What a preflight check can see.</summary>
/// <param name="Plan">What would run.</param>
/// <param name="Connection">An open connection to the Target, or <see langword="null"/> when it is not a database.</param>
/// <param name="HasPreDeploymentScripts">Whether scripts of the project run before the plan, and can change the data.</param>
public sealed record PreflightContext(DeploymentPlan Plan, NpgsqlConnection? Connection, bool HasPreDeploymentScripts = false);

/// <summary>
/// Looks for what would make a deployment fail or do harm, before anything is written or runs. An error stops the
/// deployment.
/// </summary>
public interface IPreflightCheck
{
    /// <summary>What it checks, for the report.</summary>
    Message Description { get; }

    /// <summary>Whether it only runs just before a publish, because it reads the data of users.</summary>
    bool ReadsData => false;

    /// <summary>Reports what is wrong.</summary>
    Task CheckAsync(PreflightContext context, DiagnosticBag diagnostics, CancellationToken cancellationToken);
}

/// <summary>A check that ran.</summary>
/// <param name="Description">What it checks.</param>
/// <param name="Diagnostics">What it found.</param>
public sealed record PreflightResult(Message Description, ImmutableArray<Diagnostic> Diagnostics);

/// <summary>The preflight checks.</summary>
public static class Preflight
{
    /// <summary>The checks of every deployment.</summary>
    public static ImmutableArray<IPreflightCheck> Checks { get; } = [new RolesCheck(), new DataLossCheck()];

    /// <summary>Runs checks.</summary>
    /// <param name="checks">Normally <see cref="Checks"/>.</param>
    /// <param name="context">What they see.</param>
    /// <param name="isPublish">Whether the plan is about to run.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public static async Task<ImmutableArray<PreflightResult>> RunAsync(
        IEnumerable<IPreflightCheck> checks, PreflightContext context, bool isPublish, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var results = ImmutableArray.CreateBuilder<PreflightResult>();
        foreach (var check in checks.Where(check => isPublish || !check.ReadsData))
        {
            var diagnostics = new DiagnosticBag();
            await check.CheckAsync(context, diagnostics, cancellationToken);
            results.Add(new(check.Description, diagnostics.ToImmutable()));
        }

        return results.ToImmutable();
    }
}

/// <summary>The roles that the plan names exist (ADR 0004).</summary>
public sealed class RolesCheck : IPreflightCheck
{
    /// <summary>PGDT4009: a role that does not exist.</summary>
    public static readonly DiagnosticDescriptor MissingRole = new("PGDT4009", DiagnosticSeverity.Error);

    /// <inheritdoc />
    public Message Description => DeploymentMessages.PreflightRoles();

    /// <inheritdoc />
    public async Task CheckAsync(PreflightContext context, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(diagnostics);
        string[] roles = [.. context.Plan.Operations.SelectMany(operation => operation.Roles).Distinct().Order(StringComparer.Ordinal)];
        if (roles.Length == 0 || context.Connection is null)
        {
            return;
        }

        await using var command = new NpgsqlCommand("SELECT rolname::pg_catalog.text FROM pg_catalog.pg_roles WHERE rolname = ANY ($1)", context.Connection);
        command.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = roles, NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text });
        var found = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            found.Add(reader.GetString(0));
        }

        diagnostics.AddRange(roles.Where(role => !found.Contains(role)).Select(role => new Diagnostic(MissingRole, null, DeploymentMessages.PGDT4009(role))));
    }
}

/// <summary>No operation destroys data that is there, unless the user accepts it.</summary>
public sealed class DataLossCheck : IPreflightCheck
{
    /// <inheritdoc />
    public Message Description => DeploymentMessages.PreflightDataLoss();

    /// <inheritdoc />
    public bool ReadsData => true;

    /// <inheritdoc />
    public async Task CheckAsync(PreflightContext context, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(diagnostics);
        if (!context.Plan.Comparison.Context.Options.Get(DeploymentOptions.BlockOnPossibleDataLoss))
        {
            return;
        }

        // A pre-deployment script can save the data: the deployment looks once it has run.
        var operations = context.Plan.Operations.Where(operation => operation.DataLoss is not null && (operation.DataLossCondition is null || !context.HasPreDeploymentScripts)).ToList();
        await using var renames = context.Connection is null || context.Plan.Renames.IsEmpty || operations.TrueForAll(operation => operation.DataLossCondition is null) ? null
            : await context.Connection.BeginTransactionAsync(cancellationToken);
        if (renames is not null && !await TryRenamesAsync(context.Plan, renames, diagnostics, cancellationToken))
        {
            return;
        }

        foreach (var operation in operations)
        {
            if (operation.DataLossCondition is null || context.Connection is null || await IsTrueAsync(operation, context.Connection, cancellationToken))
            {
                diagnostics.Add(new(DeploymentPlan.DataLoss, null, DeploymentMessages.PGDT4002(operation.Description, operation.DataLoss!, DeploymentMessages.ResultNothing())));
            }
        }
    }

    /// <summary>The conditions use the new names, so everything must have them for a moment.</summary>
    /// <returns><see langword="false"/> after a Diagnostic: the deployment would fail there too.</returns>
    private static async Task<bool> TryRenamesAsync(DeploymentPlan plan, NpgsqlTransaction transaction, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        if (plan.Comparison.Context.Options.Get(DeploymentOptions.LockTimeout) is > 0 and var wait)
        {
            await ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"SET LOCAL lock_timeout = '{wait}s'"));
        }

        foreach (var operation in plan.Renames)
        {
            try
            {
                await ExecuteAsync(operation.Sql);
            }
            catch (PostgresException exception)
            {
                diagnostics.Add(new(DeploymentExecutor.StepFailed, null, DeploymentMessages.PGDT4010(operation.Description, exception.MessageText, DeploymentMessages.ResultNothing())));
                return false;
            }
        }

        return true;

        async Task ExecuteAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, transaction.Connection, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task<bool> IsTrueAsync(Operation operation, NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"SELECT {operation.DataLossCondition}", connection);
        return await command.ExecuteScalarAsync(cancellationToken) is not false;
    }
}
