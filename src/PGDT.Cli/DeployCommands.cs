using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Npgsql;
using PGDT.Comparison;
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

    private static readonly CommandOption Include = new("--include", "<id>", CliMessages.HelpOptionInclude()) { IsRepeatable = true };
    private static readonly CommandOption Exclude = new("--exclude", "<id>", CliMessages.HelpOptionExclude()) { IsRepeatable = true };
    private static readonly CommandOption SelectionFile = new("--selection-file", "<path>", CliMessages.HelpOptionSelectionFile());

    /// <summary>PGDT0028: a selection file that cannot be used.</summary>
    public static readonly DiagnosticDescriptor UnusableSelection = new("PGDT0028", DiagnosticSeverity.Error);

    /// <summary>The options that the three commands have.</summary>
    private static readonly ImmutableArray<CommandOption> DeploymentCommandOptions =
        [Source, Target, Profile, Variable, Include, Exclude, SelectionFile, Authentication, PasswordsFromInput, .. FlagsOf(OptionScope.Deployment), .. FlagsOf(OptionScope.Comparison)];

    internal static string ToolVersion =>
        typeof(CommandLineTool).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    private ExitCode Script(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics) => Deploy(invocation, isPublish: false, out diagnostics, (deployment, context, problems) =>
    {
        if (deployment.Script is not { } script)
        {
            return Task.FromResult(ExitCode.ToolFailure);
        }

        invocation.Result.Text = script.ToString;
        WriteDeployment(invocation, context, writer =>
        {
            writer.WriteNumber("steps", script.Count);
            writer.WriteString("script", script.ToString());
        });
        return Task.FromResult(ExitCode.Success);
    });

    private ExitCode ReportDeployment(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics) => Deploy(invocation, isPublish: false, out diagnostics, (deployment, context, problems) =>
    {
        var report = new DeploymentReport(_catalog, invocation.Culture, context.Content, deployment);
        (invocation.Result.Text, invocation.Result.Markdown, invocation.Result.Json) = (report.ToText, report.ToMarkdown, report.WriteJson);
        return Task.FromResult(deployment.Script is null ? ExitCode.ToolFailure : ExitCode.Success);
    });

    private ExitCode Publish(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics) => Deploy(invocation, isPublish: true, out diagnostics, async (deployment, context, problems) =>
    {
        var script = deployment.Script;
        var isTrial = context.Content.IsTrial;
        var (outcome, lastStep) = (PublishOutcome.Failed, 0);
        WriteDeployment(invocation, context, writer =>
        {
            writer.WriteString("outcome", JsonNamingPolicy.CamelCase.ConvertName(outcome.ToString()));
            writer.WriteBoolean("dryRun", isTrial);
            writer.WriteNumber("steps", script?.Count ?? 0);
            writer.WriteNumber("lastStep", lastStep);
        });
        if (deployment.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            outcome = deployment.IsBlockedByDataLoss ? PublishOutcome.Blocked : outcome;
        }
        else if (script!.Count == 0)
        {
            outcome = PublishOutcome.NothingToDo;
            Say(invocation, CliMessages.PublishNothing());
        }
        else if (await DeploymentExecutor.RunAsync(context.Database!, context.Connection!, script, context.Options, isTrial, Show, problems, invocation.CancellationToken))
        {
            outcome = isTrial ? PublishOutcome.Tried : PublishOutcome.Published;
            Say(invocation, isTrial ? CliMessages.PublishTried(script.Count) : CliMessages.PublishDone(script.Count));
        }
        else if (problems.ToImmutable().Any(diagnostic => diagnostic.Descriptor == DeploymentPlan.DataLoss))
        {
            outcome = PublishOutcome.Blocked;
        }

        return outcome switch
        {
            PublishOutcome.Failed => ExitCode.ToolFailure,
            PublishOutcome.Blocked => ExitCode.DataLossBlocked,
            _ => ExitCode.Success,
        };

        // The preparation is not something to follow.
        void Show(DeploymentProgress progress)
        {
            if (progress.Step.Number > 0)
            {
                lastStep = progress.Step.Number;
                Say(invocation, progress.IsSkipped
                    ? CliMessages.PublishSkipped(progress.Step.Number, progress.Count, progress.Step.Description)
                    : CliMessages.PublishStep(progress.Step.Number, progress.Count, progress.Step.Description));
            }

            // Not the one of a script of the project: a variable in it can be a secret.
            if (invocation.Verbosity == Verbosity.Detailed && progress.Step.Operation is { } operation)
            {
                foreach (var line in operation.Sql.Split('\n'))
                {
                    WriterFor(invocation).WriteLine($"    {line.TrimEnd('\r')}");
                }
            }
        }
    });

    /// <summary>The JSON of a command that prepares a deployment.</summary>
    private void WriteDeployment(Invocation invocation, DeploymentInput context, Action<Utf8JsonWriter> writeRest) => invocation.Result.Json = writer =>
    {
        ReportRenderer.WriteSide(writer, "source", context.Content.Source);
        ReportRenderer.WriteSide(writer, "target", context.Content.Target);
        new ReportRenderer(_catalog, invocation.Culture).WriteSelection(writer, context.Content.Selection);
        writeRest(writer);
    };

    /// <summary>Does what the three commands have in common.</summary>
    private ExitCode Deploy(
        Invocation invocation, bool isPublish, out ImmutableArray<Diagnostic> diagnostics, Func<PreparedDeployment, DeploymentInput, DiagnosticBag, Task<ExitCode>> finish)
    {
        var problems = new DiagnosticBag();
        var result = ReadProfile(invocation.Values, problems) is { } profile
            && ReadOptions(invocation.Values, profile.Options, problems) is { } options
            && ReadVariables(invocation.Values, profile.Variables, problems) is { } variables
            && ReadSelection(invocation.Values, problems) is { } selection
                ? DeployAsync(invocation, isPublish, profile with { Options = options, Variables = variables }, selection, problems, finish).GetAwaiter().GetResult()
                : ExitCode.ToolFailure;
        diagnostics = problems.ToImmutable();
        return result;
    }

    private async Task<ExitCode> DeployAsync(
        Invocation invocation, bool isPublish, PublishProfile profile, DifferenceSelection selection, DiagnosticBag problems, Func<PreparedDeployment, DeploymentInput, DiagnosticBag, Task<ExitCode>> finish)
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

        var selected = selection.Apply(ElementKinds.All, sides.Compare(profile.Options), sides.Target.Side.PostgresVersion);
        problems.AddRange(selected.Diagnostics);
        if (selected.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            return ExitCode.ToolFailure;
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
            Selection = selection.IsAll ? null : selected,
            IsTrial = invocation.Values.ContainsKey(DryRun),
        };
        try
        {
            var deployment = await PreparedDeployment.CreateAsync(ElementKinds.All, selected.Comparison, content, _catalog, connection, isPublish, invocation.CancellationToken);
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

    /// <summary>The Differences that the user chose.</summary>
    private DifferenceSelection? ReadSelection(IReadOnlyDictionary<CommandOption, string> values, DiagnosticBag problems)
    {
        var (include, exclude) = (Ids(Include), Ids(Exclude));
        if (!values.TryGetValue(SelectionFile, out var path))
        {
            return new(include, exclude);
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(Path.GetFullPath(path, _currentDirectory)));
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("schemaVersion", out var version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var number) && number == 1
                && Read(root, "include") is { } included && Read(root, "exclude") is { } excluded
                && root.EnumerateObject().All(property => property.Name is "schemaVersion" or "include" or "exclude" or "$schema"))
            {
                // An empty list of a file means nothing at all, and not everything as without a list.
                if (root.TryGetProperty("include", out _) && included.IsEmpty && include.IsEmpty)
                {
                    problems.Add(new(UnusableSelection, null, CliMessages.PGDT0028(path, CliMessages.SelectionEmpty())));
                    return null;
                }

                return new([.. include, .. included], [.. exclude, .. excluded]);
            }

            problems.Add(new(UnusableSelection, null, CliMessages.PGDT0028(path, CliMessages.SelectionContent())));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            problems.Add(new(UnusableSelection, null, CliMessages.PGDT0028(path, CliMessages.SelectionContent())));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problems.Add(new(UnusableSelection, null, CliMessages.PGDT0028(path, CliMessages.SideUnreadable())));
        }

        return null;

        ImmutableArray<string> Ids(CommandOption option) => values.TryGetValue(option, out var all) ? [.. all.Split(CommandArguments.Separator)] : [];

        static ImmutableArray<string>? Read(JsonElement root, string name) =>
            !root.TryGetProperty(name, out var list) ? []
            : list.ValueKind == JsonValueKind.Array && list.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String) ? [.. list.EnumerateArray().Select(item => item.GetString()!)]
            : null;
    }

    /// <summary>How <c>pgdt publish</c> ended, for programs.</summary>
    private enum PublishOutcome
    {
        /// <summary>Something went wrong: the Diagnostics say what.</summary>
        Failed,

        /// <summary>The target has the structure of the source.</summary>
        Published,

        /// <summary>A trial went well, and nothing was changed.</summary>
        Tried,

        /// <summary>The target already has the structure of the source.</summary>
        NothingToDo,

        /// <summary>Data would be destroyed, and nothing was changed.</summary>
        Blocked,
    }

    /// <summary>What a deployment works with.</summary>
    private sealed record DeploymentInput(ScriptContent Content, OptionSet Options, DatabaseConnection? Database, NpgsqlConnection? Connection);
}
