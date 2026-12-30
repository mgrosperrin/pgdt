using Npgsql;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Database;
using PGDT.Parsing;
using PGDT.Text;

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

    // Npgsql has no name for it.
    private const string UnsafeNewEnumValueUsage = "55P04";

    /// <summary>PGDT4015: a trial cannot go further.</summary>
    public static readonly DiagnosticDescriptor TrialStopped = new("PGDT4015", DiagnosticSeverity.Warning);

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
    /// <param name="cancellationToken">
    /// Stops the work. The open transaction is then cancelled, and a Diagnostic says what stays applied.
    /// </param>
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
        var (isOpen, isOpening, isCommitting, committed) = (false, false, false, 0);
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
                    (isOpening, isCommitting) = (!isOpen && statement.IsTransactionControl, isOpen && statement.IsTransactionControl);
                    await ExecuteAsync(InOnePiece(statement.Sql));
                    if (statement.IsTransactionControl)
                    {
                        isOpen = statement.Sql == "BEGIN";
                    }

                    // Without a transaction, a statement counts as soon as it has run.
                    committed = isOpen ? committed : Math.Max(committed, step.Number);
                }
            }
            catch (PostgresException exception) when (isTrial && exception.SqlState == UnsafeNewEnumValueUsage)
            {
                // The deployment commits the value first, which a trial must not do.
                diagnostics.Add(new(TrialStopped, null, DeploymentMessages.PGDT4015(step.Number, step.Description)));
                await RollBackAsync();
                return true;
            }
            catch (Exception exception) when (DatabaseConnection.IsFailure(exception) || (exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                // The server can have committed before the connection broke.
                var result = isCommitting && exception is not PostgresException ? DeploymentMessages.ResultUnknown()
                    : !isOpen && !isOpening && step.Number > 0 ? DeploymentMessages.ResultOutside()
                    : committed == 0 ? DeploymentMessages.ResultNothing()
                    : DeploymentMessages.ResultPartial(committed);
                var name = step.Number == 0 ? DeploymentMessages.FailedPreparation(step.Description) : DeploymentMessages.FailedStep(step.Number, script.Count, step.Description);
                diagnostics.Add(cancellationToken.IsCancellationRequested ? new(StepFailed, null, DeploymentMessages.PGDT4010(name, DeploymentMessages.FailedStopped(), result))
                    : step.Guarded is { } guarded && exception is PostgresException { SqlState: PostgresErrorCodes.RaiseException }
                        ? new(DeploymentPlan.DataLoss, null, DeploymentMessages.PGDT4002(guarded.Description, guarded.DataLoss!, result))
                    : new(StepFailed, null, DeploymentMessages.PGDT4010(name, step.Hide(database.Explain(exception)), result)));
                await RollBackAsync();
                return false;
            }
        }

        if (isTrial)
        {
            await ExecuteAsync("ROLLBACK");
        }

        return true;

        async Task ExecuteAsync(string sql)
        {
            // Npgsql cuts the text of a command at each semicolon, even in the body of a function. A batch sends it as it is.
            await using var batch = new NpgsqlBatch(connection) { Timeout = timeout };
            batch.BatchCommands.Add(new(sql));
            await batch.ExecuteNonQueryAsync(cancellationToken);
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

    /// <summary>
    /// Npgsql cuts a command at each semicolon, even inside <c>BEGIN ATOMIC ... END</c>. It does not look inside a
    /// text, and creating a routine there is the same.
    /// </summary>
    private static string InOnePiece(string sql)
    {
        if (!sql.Contains(';', StringComparison.Ordinal))
        {
            return sql;
        }

        var tokens = PostgresSqlParser.Instance.Scan(SourceText.From(sql));
        return tokens.IsWord(0, "CREATE") && Enumerable.Range(0, tokens.Count).Any(index => tokens.IsSymbol(index, ";"))
            ? $"DO {SqlLiteral.DollarQuote($"BEGIN EXECUTE {SqlLiteral.DollarQuote(sql)}; END")}"
            : sql;
    }
}
