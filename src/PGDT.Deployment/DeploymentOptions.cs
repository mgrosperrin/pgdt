using System.Diagnostics.CodeAnalysis;
using PGDT.Core.Options;

namespace PGDT.Deployment;

/// <summary>How changes are put in transactions.</summary>
public enum TransactionMode
{
    /// <summary>One transaction, except around what PostgreSQL refuses in one.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "It is the value that users write.")]
    Single,

    /// <summary>One transaction for each step.</summary>
    PerBatch,

    /// <summary>None: each statement is on its own.</summary>
    None,
}

/// <summary>What to do when nobody can tell whether two values are the same.</summary>
public enum UnverifiableAction
{
    /// <summary>Say it, and go on.</summary>
    Warn,

    /// <summary>Go on.</summary>
    Ignore,

    /// <summary>Stop.</summary>
    Fail,
}

/// <summary>The general options of a deployment. Element kinds have their own.</summary>
public static class DeploymentOptions
{
    /// <summary>Drops what only the Target has.</summary>
    public static readonly OptionDefinition<bool> DropObjectsNotInSource =
        OptionDefinition.Flag("dropObjectsNotInSource", OptionScope.Deployment, DeploymentMessages.OptionDropObjectsNotInSource());

    /// <summary>Stops before stored data is destroyed.</summary>
    public static readonly OptionDefinition<bool> BlockOnPossibleDataLoss =
        OptionDefinition.Flag("blockOnPossibleDataLoss", OptionScope.Deployment, DeploymentMessages.OptionBlockOnPossibleDataLoss(), defaultValue: true);

    /// <summary>How changes are put in transactions.</summary>
    public static readonly OptionDefinition<TransactionMode> TransactionMode =
        OptionDefinition.Choice("transactionMode", OptionScope.Deployment, DeploymentMessages.OptionTransactionMode(), Deployment.TransactionMode.Single);

    /// <summary>How many seconds a statement can wait for a lock. Zero: the setting of the server.</summary>
    public static readonly OptionDefinition<int> LockTimeout =
        OptionDefinition.Number("lockTimeout", OptionScope.Deployment, DeploymentMessages.OptionLockTimeout(), 0);

    /// <summary>How many seconds the server lets a statement run. Zero: the setting of the server.</summary>
    public static readonly OptionDefinition<int> StatementTimeout =
        OptionDefinition.Number("statementTimeout", OptionScope.Deployment, DeploymentMessages.OptionStatementTimeout(), 0);

    /// <summary>How many seconds PGDT waits for the answer to a statement. Zero: as long as it takes.</summary>
    public static readonly OptionDefinition<int> CommandTimeout =
        OptionDefinition.Number("commandTimeout", OptionScope.Deployment, DeploymentMessages.OptionCommandTimeout(), 0);

    /// <summary>What to do about values that nobody can compare.</summary>
    public static readonly OptionDefinition<UnverifiableAction> OnUnverifiable =
        OptionDefinition.Choice("onUnverifiable", OptionScope.Deployment, DeploymentMessages.OptionOnUnverifiable(), UnverifiableAction.Warn);
}
