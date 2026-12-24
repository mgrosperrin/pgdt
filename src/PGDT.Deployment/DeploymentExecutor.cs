using Npgsql;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Options;
using PGDT.Database;

namespace PGDT.Deployment;

/// <summary>What a deployment does right now.</summary>
/// <param name="Step">The step that starts.</param>
/// <param name="Count">The number of the last step.</param>
/// <param name="IsSkipped">Whether a trial leaves it out, because PostgreSQL could not cancel it.</param>
public sealed record DeploymentProgress(ScriptStep Step, int Count, bool IsSkipped);

/// <summary>Runs Deployment scripts.</summary>
public static class DeploymentExecutor
{
    /// <summary>PGDT4010: the server refused a step.</summary>
    public static readonly DiagnosticDescriptor StepFailed = new("PGDT4010", DiagnosticSeverity.Error);

    /// <summary>PGDT4011: a trial cannot check everything.</summary>
    public static readonly DiagnosticDescriptor NotTried = new("PGDT4011", DiagnosticSeverity.Warning);

    /// <summary>Runs a script, statement by statement.</summary>
    /// <param name="database">Where.</param>
    /// <param name="connection">An open connection to it, which nothing else uses.</param>
    /// <param name="script">What.</param>
    /// <param name="options">The options of the deployment.</param>
    /// <param name="isTrial">
    /// Whether to cancel everything at the end. All is then in one transaction, and what cannot be is left out.
    /// </param>
    /// <param name="progress">Told about each step before it starts.</param>
    /// <param name="diagnostics">Where to report a failure.</param>
    /// <param name="cancellationToken">Stops the work. The open transaction is then cancelled.</param>
    /// <returns>Whether everything ran.</returns>
    public static async Task<bool> RunAsync(
        DatabaseConnection database, NpgsqlConnection connection, DeploymentScript script, OptionSet options, bool isTrial,
        Action<DeploymentProgress> progress, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(progress);
        ArgumentNullException.ThrowIfNull(diagnostics);
        var timeout = options.Get(DeploymentOptions.CommandTimeout);
        var (isOpen, isCommitting, committed) = (false, false, 0);
        if (isTrial)
        {
            await ExecuteAsync("BEGIN");
            isOpen = true;
        }

        foreach (var step in script.Steps)
        {
            var isSkipped = isTrial && step.Operation is { NonTransactional: true };
            progress(new(step, script.Count, isSkipped));
            if (isSkipped)
            {
                diagnostics.Add(new(NotTried, null, DeploymentMessages.PGDT4011(step.Number, step.Description)));
                continue;
            }

            try
            {
                foreach (var statement in step.Statements.Where(statement => !isTrial || !statement.IsTransactionControl))
                {
                    isCommitting = isOpen && statement.IsTransactionControl;
                    await ExecuteAsync(statement.Sql);
                    if (statement.IsTransactionControl)
                    {
                        isOpen = statement.Sql == "BEGIN";
                    }

                    // Without a transaction, a statement counts as soon as it has run.
                    committed = isOpen ? committed : step.Number;
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && DatabaseConnection.IsFailure(exception))
            {
                var reason = database.Explain(exception);

                // The server can have committed before the connection broke.
                var isUnknown = isCommitting && exception is not PostgresException;
                diagnostics.Add(new(StepFailed, null, step.Number == 0
                    ? DeploymentMessages.PGDT4010(Before(step), reason, Result(isUnknown))
                    : DeploymentMessages.PGDT4010(DeploymentMessages.FailedStep(step.Number, script.Count, step.Description), reason, Result(isUnknown))));
                await RollBackAsync();
                return false;
            }
            catch (OperationCanceledException)
            {
                await RollBackAsync();
                throw;
            }
        }

        if (isTrial)
        {
            await ExecuteAsync("ROLLBACK");
        }

        return true;

        static Message Before(ScriptStep step) => DeploymentMessages.FailedPreparation(step.Description);

        Message Result(bool isUnknown) => isUnknown ? DeploymentMessages.ResultUnknown() : committed == 0 ? DeploymentMessages.ResultNothing() : DeploymentMessages.ResultPartial(committed);

        async Task ExecuteAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = timeout };
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        // The server does it too when the connection closes, but only once it notices.
        async Task RollBackAsync()
        {
            if (!isOpen)
            {
                return;
            }

            try
            {
                await using var command = new NpgsqlCommand("ROLLBACK", connection);
                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch (Exception exception) when (DatabaseConnection.IsFailure(exception) || exception is InvalidOperationException)
            {
                // The connection is gone, and the transaction with it.
            }
        }
    }
}
