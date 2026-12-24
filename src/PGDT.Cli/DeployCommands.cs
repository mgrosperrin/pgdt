using System.Collections.Immutable;
using System.Reflection;
using Npgsql;
using PGDT.Core.Diagnostics;
using PGDT.Core.Options;
using PGDT.Database;
using PGDT.Deployment;
using PGDT.Elements;

namespace PGDT.Cli;

/// <summary><c>pgdt script</c>, <c>pgdt report</c> and <c>pgdt publish</c>.</summary>
internal sealed partial class CommandLineTool
{
    private static readonly CommandOption Profile = new("--profile", "<path>", CliMessages.HelpOptionProfile());
    private static readonly CommandOption Variable = new("--var", "<name>=<value>", CliMessages.HelpOptionVar()) { IsRepeatable = true };
    private static readonly CommandOption ScriptOutput = Report with { Description = CliMessages.HelpOptionScript() };
    private static readonly CommandOption DryRun = new("--dry-run", null, CliMessages.HelpOptionDryRun());

    /// <summary>The options that the three commands have.</summary>
    private static readonly ImmutableArray<CommandOption> DeploymentCommandOptions =
        [Source, Target, Profile, Variable, PasswordsFromInput, .. FlagsOf(OptionScope.Deployment), .. FlagsOf(OptionScope.Comparison)];

    private static string ToolVersion =>
        typeof(CommandLineTool).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    private ExitCode Script(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics) => Deploy(invocation, isPublish: false, out diagnostics, (deployment, _, problems) =>
        Task.FromResult(deployment.Script is null ? ExitCode.ToolFailure : WriteResult(invocation.Values, problems, deployment.Script.ToString())));

    private ExitCode ReportDeployment(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics) => Deploy(invocation, isPublish: false, out diagnostics, (deployment, context, problems) =>
    {
        var report = new DeploymentReport(_catalog, invocation.Culture, context.Content, deployment);
        var result = WriteResult(invocation.Values, problems, invocation.Values.GetValueOrDefault(Format) switch
        {
            "json" => report.ToJson(),
            "markdown" => report.ToMarkdown(),
            _ => report.ToText(),
        });
        return Task.FromResult(result == ExitCode.Success && deployment.Script is null ? ExitCode.ToolFailure : result);
    });

    private ExitCode Publish(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics) => Deploy(invocation, isPublish: true, out diagnostics, async (deployment, context, problems) =>
    {
        if (deployment.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            return deployment.IsBlockedByDataLoss ? ExitCode.DataLossBlocked : ExitCode.ToolFailure;
        }

        var script = deployment.Script!;
        if (script.Count == 0)
        {
            Say(CliMessages.PublishNothing());
            return ExitCode.Success;
        }

        var isTrial = context.Content.IsTrial;
        if (!await DeploymentExecutor.RunAsync(context.Database!, context.Connection!, script, context.Options, isTrial, Show, problems, invocation.CancellationToken))
        {
            return problems.ToImmutable().Any(diagnostic => diagnostic.Descriptor == DeploymentPlan.DataLoss) ? ExitCode.DataLossBlocked : ExitCode.ToolFailure;
        }

        Say(isTrial ? CliMessages.PublishTried(script.Count) : CliMessages.PublishDone(script.Count));
        return ExitCode.Success;

        // The preparation is not something to follow.
        void Show(DeploymentProgress progress)
        {
            if (progress.Step.Number > 0)
            {
                Say(progress.IsSkipped
                    ? CliMessages.PublishSkipped(progress.Step.Number, progress.Count, progress.Step.Description)
                    : CliMessages.PublishStep(progress.Step.Number, progress.Count, progress.Step.Description));
            }
        }

        void Say(Core.Messages.Message message) => _output.WriteLine(_catalog.Render(message, invocation.Culture));
    });

    /// <summary>Does what the three commands have in common.</summary>
    private ExitCode Deploy(
        Invocation invocation, bool isPublish, out ImmutableArray<Diagnostic> diagnostics, Func<PreparedDeployment, DeploymentInput, DiagnosticBag, Task<ExitCode>> finish)
    {
        var problems = new DiagnosticBag();
        var result = CheckFormat(invocation.Values, problems)
            && ReadProfile(invocation.Values, problems) is { } profile
            && ReadOptions(invocation.Values, profile.Options, problems) is { } options
            && ReadVariables(invocation.Values, profile.Variables, problems) is { } variables
                ? DeployAsync(invocation, isPublish, profile with { Options = options, Variables = variables }, problems, finish).GetAwaiter().GetResult()
                : ExitCode.ToolFailure;
        diagnostics = problems.ToImmutable();
        return result;
    }

    private async Task<ExitCode> DeployAsync(
        Invocation invocation, bool isPublish, PublishProfile profile, DiagnosticBag problems, Func<PreparedDeployment, DeploymentInput, DiagnosticBag, Task<ExitCode>> finish)
    {
        var loader = CreateLoader(invocation, problems);
        if (FindTarget(invocation.Values, profile, loader, problems) is not { } target)
        {
            return ExitCode.ToolFailure;
        }

        if (isPublish && !target.IsDatabase)
        {
            problems.Add(new(WrongArguments, null, CliMessages.PGDT0004(CliMessages.UsagePublishTarget())));
            return ExitCode.ToolFailure;
        }

        await using var sides = await LoadAsync(invocation, loader, target);
        if (sides is null)
        {
            return loader.HasProjectErrors ? ExitCode.ProjectErrors : ExitCode.ToolFailure;
        }

        var database = sides.Target.Database;
        await using var connection = database is null ? null : await database.OpenAsync(problems, invocation.CancellationToken);
        if (database is not null && connection is null)
        {
            return ExitCode.ToolFailure;
        }

        var content = new ScriptContent(ToolVersion, sides.Source.Side, sides.Target.Side)
        {
            PreDeploymentScripts = sides.Source.PreDeploymentScripts,
            PostDeploymentScripts = sides.Source.PostDeploymentScripts,
            Variables = profile.Variables,
            IsTrial = invocation.Values.ContainsKey(DryRun),
        };
        try
        {
            var deployment = await PreparedDeployment.CreateAsync(ElementKinds.All, sides.Compare(profile.Options), content, _catalog, connection, isPublish, invocation.CancellationToken);
            problems.AddRange(deployment.Diagnostics);
            return await finish(deployment, new(content, profile.Options, database, connection), problems);
        }
        catch (Exception exception) when (!invocation.CancellationToken.IsCancellationRequested && database is not null && DatabaseConnection.IsFailure(exception))
        {
            problems.Add(database.Failure(exception));
            return ExitCode.ToolFailure;
        }
    }

    /// <summary>The Target: from the command line, or else from the environment variable that the profile names.</summary>
    private SideRequest? FindTarget(IReadOnlyDictionary<CommandOption, string> values, PublishProfile profile, SideLoader loader, DiagnosticBag problems)
    {
        if (values.TryGetValue(Target, out var text))
        {
            return new(text, loader.IsDatabase(text));
        }

        if (profile.ConnectionVariable is not { } variable)
        {
            problems.Add(new(WrongArguments, null, CliMessages.PGDT0004(CliMessages.UsageMissing(Target.Name))));
            return null;
        }

        if (_environment(variable) is { Length: > 0 } connection)
        {
            return new(connection, IsDatabase: true);
        }

        problems.Add(PublishProfile.NotUsable(values[Profile], CliMessages.ProfileNoVariable(variable)));
        return null;
    }

    private PublishProfile? ReadProfile(IReadOnlyDictionary<CommandOption, string> values, DiagnosticBag problems)
    {
        if (!values.TryGetValue(Profile, out var path))
        {
            return PublishProfile.Empty;
        }

        try
        {
            return PublishProfile.Read(File.ReadAllBytes(Path.GetFullPath(path, _currentDirectory)), path, AllOptions, problems);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problems.Add(PublishProfile.NotUsable(path, CliMessages.SideUnreadable()));
            return null;
        }
    }

    /// <summary>The variables with those of the command line. A value can be a secret, so no message has it.</summary>
    private static ImmutableSortedDictionary<string, string>? ReadVariables(
        IReadOnlyDictionary<CommandOption, string> values, ImmutableSortedDictionary<string, string> variables, DiagnosticBag problems)
    {
        foreach (var text in values.TryGetValue(Variable, out var all) ? all.Split(CommandArguments.Separator) : [])
        {
            var parts = text.Split('=', 2);
            if (parts.Length < 2 || !ScriptVariables.IsName(parts[0]))
            {
                problems.Add(new(WrongArguments, null, CliMessages.PGDT0004(CliMessages.UsageVar())));
                return null;
            }

            variables = variables.SetItem(parts[0], parts[1]);
        }

        return variables;
    }

    /// <summary>What a deployment works with.</summary>
    private sealed record DeploymentInput(ScriptContent Content, OptionSet Options, DatabaseConnection? Database, NpgsqlConnection? Connection);
}
