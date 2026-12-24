using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Package;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.Deployment;

/// <summary>What a part of a Deployment script is for.</summary>
public enum ScriptStepKind
{
    /// <summary>Settings of the session, and checks that stop everything before the first change.</summary>
    Preparation,

    /// <summary>A pre-deployment script of the project.</summary>
    PreDeployment,

    /// <summary>An operation of the plan.</summary>
    Operation,

    /// <summary>A post-deployment script of the project.</summary>
    PostDeployment,
}

/// <summary>A statement of a script.</summary>
/// <param name="Sql">Without its final semicolon.</param>
/// <param name="IsTransactionControl">Whether it is a <c>BEGIN</c> or a <c>COMMIT</c>.</param>
public sealed record ScriptStatement(string Sql, bool IsTransactionControl = false);

/// <summary>A step of a script: what a progress line, or an error, is about.</summary>
/// <param name="Number">From 1, or 0 for a preparation, which is not a step for people.</param>
/// <param name="Kind">What it is for.</param>
/// <param name="Description">What it does, for people.</param>
/// <param name="Statements">What to run, in order.</param>
/// <param name="Operation">The operation, when it is one.</param>
public sealed record ScriptStep(
    int Number, ScriptStepKind Kind, Message Description, ImmutableArray<ScriptStatement> Statements, Operation? Operation = null)
{
    /// <summary>The text of a script of the project, comments included.</summary>
    internal string? Text { get; init; }
}

/// <summary>
/// A Deployment script. Running its statements one by one is the same as running its text: the executor does the first,
/// and a person with <c>psql</c> the second.
/// </summary>
/// <remarks>The text is always in English and the same for the same plan, whatever the machine and the language.</remarks>
public sealed class DeploymentScript
{
    /// <summary>PGDT4008: a variable without a value.</summary>
    public static readonly DiagnosticDescriptor UndefinedVariable = new("PGDT4008", DiagnosticSeverity.Error);

    /// <summary>PGDT4012: a script of the project ends the transaction of the deployment.</summary>
    public static readonly DiagnosticDescriptor TransactionInScript = new("PGDT4012", DiagnosticSeverity.Error);

    /// <summary>PGDT4013: a script of the project is not text.</summary>
    public static readonly DiagnosticDescriptor UnreadableScript = new("PGDT4013", DiagnosticSeverity.Error);

    private const string Begin = "BEGIN";
    private const string Commit = "COMMIT";

    // ROLLBACK can also go back to a savepoint, which stays inside the transaction.
    private static readonly string[] TransactionWords = ["BEGIN", "START", "COMMIT", "END", "ABORT", "ROLLBACK", "PREPARE"];

    private readonly string _header;
    private readonly IMessageCatalog _catalog;

    private DeploymentScript(string header, ImmutableArray<ScriptStep> steps, IMessageCatalog catalog) =>
        (_header, Steps, _catalog) = (header, steps, catalog);

    /// <summary>Everything that runs, in order.</summary>
    public ImmutableArray<ScriptStep> Steps { get; }

    /// <summary>The number of the last step.</summary>
    public int Count => Steps.Select(step => step.Number).DefaultIfEmpty().Max();

    /// <summary>Writes the script of a plan.</summary>
    /// <param name="plan">A plan without errors.</param>
    /// <param name="content">What else the script needs.</param>
    /// <param name="catalog">The English texts of the comments.</param>
    /// <param name="diagnostics">Where to report what is wrong.</param>
    /// <returns><see langword="null"/> after an error.</returns>
    public static DeploymentScript? Create(DeploymentPlan plan, ScriptContent content, IMessageCatalog catalog, DiagnosticBag diagnostics)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(diagnostics);
        var options = plan.Comparison.Context.Options;
        var mode = options.Get(DeploymentOptions.TransactionMode);
        var undefined = new SortedSet<string>(StringComparer.Ordinal);
        var used = new SortedSet<string>(StringComparer.Ordinal);
        var problems = new List<Diagnostic>();
        List<(ScriptStepKind Kind, Message Description, ImmutableArray<string> Statements, Operation? Operation, string? Text)> parts =
        [
            .. content.PreDeploymentScripts.Select(file => Read(file, ScriptStepKind.PreDeployment, DeploymentMessages.StepPreDeployment(file.Path))),
            .. plan.Operations.Select(operation => (ScriptStepKind.Operation, operation.Description, ImmutableArray.Create(operation.Sql), (Operation?)operation, (string?)null)),
            .. content.PostDeploymentScripts.Select(file => Read(file, ScriptStepKind.PostDeployment, DeploymentMessages.StepPostDeployment(file.Path))),
        ];
        problems.AddRange(undefined.Select(name => new Diagnostic(UndefinedVariable, null, DeploymentMessages.PGDT4008(name))));
        if (problems.Count > 0)
        {
            diagnostics.AddRange(problems);
            return null;
        }

        var steps = ImmutableArray.CreateBuilder<ScriptStep>();
        var isOpen = false;
        if (parts.Count > 0)
        {
            Add(0, ScriptStepKind.Preparation, DeploymentMessages.StepSettings(), [.. Settings(options)], null, null, needsTransaction: false);
            string[] roles = [.. plan.Operations.SelectMany(operation => operation.Roles).Distinct().Order(StringComparer.Ordinal)];
            if (roles.Length > 0)
            {
                Add(0, ScriptStepKind.Preparation, DeploymentMessages.StepRoles(), [RolesCheck(roles)], null, null, needsTransaction: true);
            }

            var guards = options.Get(DeploymentOptions.BlockOnPossibleDataLoss)
                ? plan.Operations.Select((operation, index) => (operation, Number: content.PreDeploymentScripts.Length + index + 1)).Where(item => item.operation.DataLoss is not null).ToList()
                : [];
            foreach (var (operation, number) in guards)
            {
                Add(0, ScriptStepKind.Preparation, DeploymentMessages.StepDataLoss(number), [DataLossCheck(operation, number, catalog)], null, null, needsTransaction: true);
            }

            for (var index = 0; index < parts.Count; index++)
            {
                var (kind, description, statements, operation, text) = parts[index];
                Add(index + 1, kind, description, statements, operation, text, needsTransaction: operation is not { NonTransactional: true });
            }

            if (isOpen)
            {
                Close();
            }
        }

        return new(Header(plan, content, parts.Count, used), steps.ToImmutable(), catalog);

        void Add(int number, ScriptStepKind kind, Message description, ImmutableArray<string> sql, Operation? operation, string? text, bool needsTransaction)
        {
            var statements = ImmutableArray.CreateBuilder<ScriptStatement>();
            var wantsTransaction = needsTransaction && mode != TransactionMode.None;
            if (isOpen && !wantsTransaction)
            {
                Close();
            }

            if (wantsTransaction && !isOpen)
            {
                statements.Add(new(Begin, IsTransactionControl: true));
                isOpen = true;
            }

            statements.AddRange(sql.Select(statement => new ScriptStatement(statement)));
            steps.Add(new(number, kind, description, statements.ToImmutable(), operation) { Text = text });
            if (isOpen && mode == TransactionMode.PerBatch)
            {
                Close();
            }
        }

        void Close()
        {
            steps[^1] = steps[^1] with { Statements = steps[^1].Statements.Add(new(Commit, IsTransactionControl: true)) };
            isOpen = false;
        }

        (ScriptStepKind, Message, ImmutableArray<string>, Operation?, string?) Read(PackageFile file, ScriptStepKind kind, Message description)
        {
            SourceText written;
            try
            {
                written = SourceText.FromBytes(file.Content.Span);
            }
            catch (InvalidSourceEncodingException)
            {
                problems.Add(new(UnreadableScript, null, DeploymentMessages.PGDT4013(file.Path)));
                return (kind, description, [], null, null);
            }

            var source = SourceText.From(ScriptVariables.Replace(written.Text, content.Variables, used, undefined));
            var tokens = PostgresSqlParser.Instance.Scan(source);
            var statements = PostgresSqlParser.Instance.Split(source);
            if ((mode != TransactionMode.None || content.IsTrial) && statements.Any(statement => ControlsTransaction(tokens, tokens.IndexAt(statement.Start))))
            {
                problems.Add(new(TransactionInScript, null, DeploymentMessages.PGDT4012(file.Path)));
            }

            return (kind, description, [.. statements.Select(source.GetText)], null, source.Text);
        }

        static bool ControlsTransaction(TokenList tokens, int index)
        {
            var word = TransactionWords.FirstOrDefault(word => tokens.IsWord(index, word));
            var second = index + (tokens.IsWord(index + 1, "WORK") || tokens.IsWord(index + 1, "TRANSACTION") ? 2 : 1);
            return word switch
            {
                null => false,
                "PREPARE" => tokens.IsWord(index + 1, "TRANSACTION"),
                "ROLLBACK" => !tokens.IsWord(second, "TO"),
                _ => true,
            };
        }
    }

    /// <summary>The text to review, or to run with <c>psql</c>.</summary>
    public override string ToString()
    {
        var text = new StringBuilder(_header);
        foreach (var step in Steps)
        {
            var title = OneLine(English(step.Description));
            text.Append('\n').Append(step.Number == 0 ? $"-- pgdt: {title}\n" : string.Create(CultureInfo.InvariantCulture, $"-- pgdt: step {step.Number}/{Count}: {title}\n"));
            if (step.Operation?.Reason is { } reason)
            {
                text.Append("-- ").Append(OneLine(English(reason))).Append('\n');
            }

            if (step.Text is { } script)
            {
                // As its author wrote it. The last statement can miss its semicolon, or end with a comment.
                text.Append(step.Statements is [{ IsTransactionControl: true, Sql: Begin }, ..] ? $"{Begin};\n" : "")
                    .Append(script.TrimEnd()).Append(EndsWithSemicolon(script) ? "\n" : "\n;\n")
                    .Append(step.Statements is [.., { IsTransactionControl: true, Sql: Commit }] ? $"{Commit};\n" : "");
            }
            else
            {
                foreach (var statement in step.Statements)
                {
                    text.Append(statement.Sql).Append(";\n");
                }
            }
        }

        return text.ToString();
    }

    private static bool EndsWithSemicolon(string script)
    {
        var source = SourceText.From(script);
        if (PostgresSqlParser.Instance.Split(source) is not [.., var last])
        {
            return true;
        }

        // Not in the text: a comment can have one.
        var tokens = PostgresSqlParser.Instance.Scan(source);
        return tokens.IsSymbol(tokens.IndexAt(last.End), ";");
    }

    private static IEnumerable<string> Settings(OptionSet options)
    {
        yield return "SET client_encoding = 'UTF8'";
        yield return "SET standard_conforming_strings = on";
        if (options.Get(DeploymentOptions.LockTimeout) is > 0 and var wait)
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"SET lock_timeout = '{wait}s'");
        }

        if (options.Get(DeploymentOptions.StatementTimeout) is > 0 and var run)
        {
            yield return string.Create(CultureInfo.InvariantCulture, $"SET statement_timeout = '{run}s'");
        }
    }

    private static string RolesCheck(IEnumerable<string> roles) => $"DO {SqlLiteral.DollarQuote($"""

        DECLARE
          missing text;
        BEGIN
          SELECT pg_catalog.string_agg(r.name, ', ' ORDER BY r.name COLLATE pg_catalog."C") INTO missing
          FROM pg_catalog.unnest(ARRAY[{string.Join(", ", roles.Select(SqlLiteral.Quote))}]::pg_catalog.text[]) AS r (name)
          WHERE NOT EXISTS (SELECT FROM pg_catalog.pg_roles p WHERE p.rolname = r.name);
          IF missing IS NOT NULL THEN
            RAISE EXCEPTION USING MESSAGE = 'pgdt: these roles do not exist, and PGDT never creates a role: ' || missing;
          END IF;
        END

        """.ReplaceLineEndings("\n"))}";

    private static string DataLossCheck(Operation operation, int number, IMessageCatalog catalog)
    {
        var message = string.Create(CultureInfo.InvariantCulture,
            $"pgdt: step {number} would destroy data. {OneLine(catalog.Render(operation.DataLoss!, CultureInfo.InvariantCulture))}");
        return $"DO {SqlLiteral.DollarQuote($"""

            BEGIN
              IF {operation.DataLossCondition ?? "true"} THEN
                RAISE EXCEPTION USING MESSAGE = {SqlLiteral.Quote(message)},
                  HINT = 'Save the data, or set the option blockOnPossibleDataLoss to false.';
              END IF;
            END

            """.ReplaceLineEndings("\n"))}";
    }

    private static string Header(DeploymentPlan plan, ScriptContent content, int steps, SortedSet<string> variables)
    {
        List<string> lines =
        [
            $"Deployment script of PGDT {content.ToolVersion}",
            $"Source: {Describe(content.Source)}",
            $"Target: {Describe(content.Target)}",
            string.Create(CultureInfo.InvariantCulture, $"Steps: {steps}"),
        ];
        if (variables.Count > 0)
        {
            // Not their values: they are in the text already, and one can be a secret.
            lines.Add($"Variables: {string.Join(", ", variables)}");
        }

        if (plan.Operations.Any(operation => operation.NonTransactional))
        {
            lines.Add("Some steps cannot run in a transaction. If one fails, the steps before it stay applied.");
        }

        if (steps > 0)
        {
            lines.Add("Run it with: psql -v ON_ERROR_STOP=1 -f <this file>");
        }

        return string.Concat(lines.Select(line => $"-- {OneLine(line)}\n"));

        static string Describe(ComparisonSide side) => string.Create(CultureInfo.InvariantCulture,
            $"{side.Name}{(side.Version is null ? "" : $" {side.Version}")}, PostgreSQL {side.ServerVersion ?? side.PostgresVersion.ToString(CultureInfo.InvariantCulture)}");
    }

    private string English(Message message) => _catalog.Render(message, CultureInfo.InvariantCulture);

    /// <summary>A name can have a line break, and what follows it would not be a comment any more.</summary>
    private static string OneLine(string text) => string.Concat(text.Select(character => char.IsControl(character) || character is '\u2028' or '\u2029' ? ' ' : character));
}

/// <summary>What a Deployment script has besides the operations of the plan.</summary>
/// <param name="ToolVersion">The version of PGDT.</param>
/// <param name="Source">The wanted structure.</param>
/// <param name="Target">The current structure.</param>
public sealed record ScriptContent(string ToolVersion, ComparisonSide Source, ComparisonSide Target)
{
    /// <summary>The scripts to run before the changes, in order.</summary>
    public ImmutableArray<PackageFile> PreDeploymentScripts { get; init; } = [];

    /// <summary>The scripts to run after the changes, in order.</summary>
    public ImmutableArray<PackageFile> PostDeploymentScripts { get; init; } = [];

    /// <summary>The values of <c>${Name}</c> in these scripts.</summary>
    public ImmutableSortedDictionary<string, string> Variables { get; init; } = ImmutableSortedDictionary<string, string>.Empty;

    /// <summary>Whether everything is cancelled at the end, so that nothing in the script can end the transaction.</summary>
    public bool IsTrial { get; init; }
}
