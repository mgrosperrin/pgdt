using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PGDT.VisualStudio.Database;

/// <summary>What the Publish dialog does: it says what would change, then does it when a person agrees.</summary>
/// <param name="pgdt">Does the work.</param>
/// <param name="source">What to deploy.</param>
/// <param name="target">A database, or a package for a script.</param>
/// <param name="options">The options to start with.</param>
/// <param name="selection">The ids of the chosen Differences, or nothing for all.</param>
internal sealed class PublishModel(Pgdt pgdt, Side source, Side? target, OptionValues options, IReadOnlyCollection<string>? selection = null) : Worker
{
    private static readonly JsonDocumentOptions Jsonc = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = false };

    // What the profile has besides the options, such as the variables.
    private JsonObject _profile = [];
    private string? _profileError;
    private bool _acceptsDataLoss;

    public Side Source => source;

    public Side? Target { get; private set; } = target;

    public OptionValues Options { get; } = options;

    /// <summary>The path of the profile, or nothing.</summary>
    public string? Profile { get; private set; }

    /// <summary>Whether the Differences were chosen in a comparison: the source, the target and the options are then those of it.</summary>
    public bool IsSelection => selection is not null;

    public bool CanChange => !IsBusy && !IsSelection;

    public ReportResult? Report { get; private set; }

    /// <summary>Something to read before the rest, such as a profile that is for another database.</summary>
    public string? Notice { get; private set; }

    /// <summary>What to know of the profile. It stays as long as it is true, whatever else happens.</summary>
    public string? ProfileNotice => _profileError ?? (IsSelection || NameInProfile is not { } name || name == Target?.Connection?.Name ? null
        : Target is null ? Texts.Get("NoSuchConnection", name) : Texts.Get("ProfileIsFor", name));

    /// <summary>What was done.</summary>
    public string? Outcome { get; private set; }

    /// <summary>Whether the target has another structure now, maybe only a part of the new one.</summary>
    public bool HasChangedTarget { get; private set; }

    /// <summary>The tables and columns whose data go away.</summary>
    public IReadOnlyList<string> Losses => [.. Report?.Steps.Select(step => step.DataLoss?.Message).OfType<string>() ?? []];

    public bool HasLosses => Losses.Count > 0;

    /// <summary>What is missing on the server, such as a role.</summary>
    public IReadOnlyList<string> FailedChecks => [.. Report?.Checks.Where(check => !check.Passed).Select(check => check.Message) ?? []];

    public string Summary => Report is not { Summary: { } summary } ? ""
        : Texts.Get("PublishSummary", summary.Steps, summary.Create, summary.Alter, summary.Rename, summary.Drop)
            + (summary.NonTransactional > 0 ? Environment.NewLine + Texts.Get("StepsThatStay", summary.NonTransactional) : "");

    public string TargetName => Target?.Name ?? Texts.Get("Choose");

    public string ProfileName => Profile is null ? Texts.Get("NoProfile") : Path.GetFileName(Profile);

    public string PublishLabel => HasLosses ? Texts.Get("PublishAndDestroy") : Texts.Get("Publish");

    /// <summary>All that a person has to read: what went wrong first, and the steps at the end.</summary>
    public string Text
    {
        get
        {
            List<string?> parts = [Error, ProfileNotice, Notice, Outcome, Summary, .. FailedChecks.Select(check => "✗ " + check)];
            if (HasLosses)
            {
                parts.Add(string.Join(Environment.NewLine, new[] { Texts.Get("DestroysData") }.Concat(Losses.Select(loss => "⚠ " + loss))));
            }

            parts.Add(string.Join(Environment.NewLine, Report?.Steps.Select(step => $"{step.Number}. {step.Message}") ?? []));
            return string.Join(Environment.NewLine + Environment.NewLine, parts.Where(part => !string.IsNullOrEmpty(part)));
        }
    }

    /// <summary>Whether the person agrees that data goes away.</summary>
    public bool AcceptsDataLoss
    {
        get => _acceptsDataLoss;
        set
        {
            _acceptsDataLoss = value;
            Changed();
        }
    }

    public bool CanPreview => !IsBusy && Target is not null && _profileError is null;

    public bool CanTry => CanPreview && Target?.Connection is not null && Report?.Steps.Count > 0;

    public bool CanPublish => CanTry && (!HasLosses || AcceptsDataLoss);

    public void SetTarget(Side? side)
    {
        if (!IsBusy)
        {
            Target = side;
            Forget();
        }
    }

    public void SetOption(DatabaseOption option, string value)
    {
        if (!IsBusy && Options[option] != value && option.Accepts(value))
        {
            Options[option] = value;
            Forget();
        }
    }

    private string? NameInProfile => _profile["connection"]?.ToString();

    /// <summary>Takes the options and the connection of a profile. After an error, nothing goes on without another profile.</summary>
    public void LoadProfile(string file)
    {
        try
        {
            _profile = JsonNode.Parse(File.ReadAllText(file), documentOptions: Jsonc) as JsonObject ?? throw new JsonException();
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            _profileError = exception is JsonException ? Texts.Get("NotAProfile", file) : exception.Message;
            Forget();
            return;
        }

        (Profile, _profileError) = (file, null);
        Options.ReadProfile(_profile);
        if (NameInProfile is { } name)
        {
            // Without this connection, the person chooses: the target of before is maybe the wrong one.
            Target = pgdt.Connections.Named(name) is { } connection ? Side.Of(connection) : null;
        }

        Forget();
    }

    /// <summary>Writes the options and the name of the connection in a profile. It never has a password.</summary>
    public void SaveProfile(string file)
    {
        Options.WriteProfile(_profile);
        Notice = null;
        // For pgdt, it is the name of an environment variable. One that we do not know is maybe for it.
        if (Target?.Connection is { } connection && (NameInProfile is not { } old || pgdt.Connections.Named(old) is not null))
        {
            if (Regex.IsMatch(connection.Name, @"\A[A-Za-z_][A-Za-z0-9_]*\z"))
            {
                _profile["connection"] = connection.Name;
            }
            else
            {
                _profile.Remove("connection");
                Notice = Texts.Get("ConnectionNotInProfile", connection.Name);
            }
        }

        File.WriteAllText(file, _profile.ToJsonString(new() { WriteIndented = true }).Replace("\r\n", "\n") + "\n");
        Profile = file;
        Changed();
    }

    /// <summary>Reads what a deployment would do.</summary>
    public Task<bool> PreviewAsync()
    {
        Forget();
        return !CanPreview ? Task.FromResult(false)
            : RunAsync(Texts.Get("ComparingWith", Target!.Name), async run => Show(Pgdt.Check(await run.StartAsync<ReportResult>("report"))));
    }

    /// <summary>Opens the script in an editor. Nothing is written in the folders of the person.</summary>
    public Task<bool> WriteScriptAsync() => !CanPreview ? Task.FromResult(false) : RunAsync(Texts.Get("WritingScript"), async run =>
    {
        var result = Pgdt.Check(await run.StartAsync<ScriptResult>("script"));
        if (result.Steps == 0)
        {
            Outcome = Texts.Get("NothingToDeploy");
        }
        else
        {
            await pgdt.Workbench.ShowTextAsync($"{Path.GetFileNameWithoutExtension(source.Name)}.deploy.sql", result.Script);
            Outcome = Texts.Get("ScriptIsOpen");
        }
    });

    /// <summary>Does what the report says, and nothing else.</summary>
    /// <param name="isTry">Whether to cancel everything at the end.</param>
    public async Task<bool> PublishAsync(bool isTry)
    {
        if (!(isTry ? CanTry : CanPublish))
        {
            return false;
        }

        var (agreed, hasStarted, isDone) = (Report!, false, false);
        (Notice, Outcome) = (null, null);
        await RunAsync(Texts.Get("ComparingWith", Target!.Name), async run =>
        {
            // The dialog can be open for hours. The answer is only about what it shows.
            var now = Pgdt.Check(await run.StartAsync<ReportResult>("report"));
            if (now.Content != agreed.Content)
            {
                Show(now);
                Notice = Texts.Get("PlanChanged");
                return;
            }

            Say(Texts.Get("DeployingTo", Target.Name));
            hasStarted = !isTry;
            var result = await run.StartAsync<PublishResult>("publish", isTry ? ["--dry-run"] : agreed.Steps.Any(step => step.DataLoss is not null) ? ["--block-on-possible-data-loss=false"] : []);
            hasStarted = false;
            HasChangedTarget |= !isTry;
            if (result.Result is { Outcome: "failed", LastStep: > 0 and var last } failed)
            {
                var step = agreed.Steps.FirstOrDefault(step => step.Number == last);
                throw new Failure(string.Join(Environment.NewLine, new[] { Texts.Get("StoppedAtStep", last, step?.Message ?? "") }.Concat(failed.Errors)));
            }

            var done = Pgdt.Check(result);
            Report = isTry ? Report : null;
            Outcome = done.Outcome switch
            {
                "tried" => Texts.Get("Tried"),
                "nothingToDo" => Texts.Get("AlreadyThere", Target.Name),
                _ => Texts.Get("Published", Target.Name, done.Steps),
            };
            isDone = true;
        });
        if (hasStarted)
        {
            // Cancelled in the middle.
            HasChangedTarget = true;
            Report = null;
            Notice = Texts.Get("DeploymentCancelled", Target.Name);
            Changed();
        }

        return isDone;
    }

    private void Show(ReportResult report)
    {
        (Report, _acceptsDataLoss) = (report, false);
        Outcome = report.Steps.Count == 0 ? Texts.Get("AlreadyThere", Target!.Name) : null;
    }

    /// <summary>The report is about something else now.</summary>
    private void Forget()
    {
        (Report, Notice, Outcome, Error, _acceptsDataLoss) = (null, null, null, null, false);
        Changed();
    }

    private Task<bool> RunAsync(string label, Func<Command, Task> action) => WorkAsync(label, async (progress, cancellationToken) =>
    {
        var (sides, passwords) = await pgdt.SidesAsync(("source", source), ("target", Target!));
        using var folder = new TemporaryFolder();
        // What is on the screen, and not only what is in the file.
        var profile = (JsonObject)_profile.DeepClone();
        profile.Remove("connection");
        Options.WriteProfile(profile);
        string[] arguments = [.. sides, "--profile", folder.Write(Path.GetFileName(Profile) ?? "publish.json", profile.ToJsonString()), .. selection is null ? [] : new[] { "--selection-file", folder.WriteSelection(selection) }];
        await action(new(pgdt, arguments, passwords, progress, cancellationToken));
    });

    private sealed class Command(Pgdt pgdt, string[] arguments, List<string> passwords, IProgress<string> progress, CancellationToken cancellationToken)
    {
        public Task<Run<T>> StartAsync<T>(string name, params string[] more)
            where T : Result => pgdt.RunAsync<T>([name, .. arguments, .. more], passwords, progress, cancellationToken);
    }
}
