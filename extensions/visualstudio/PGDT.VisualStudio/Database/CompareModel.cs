namespace PGDT.VisualStudio.Database;

/// <summary>One comparison: what a person chose, and its result. The tool window only shows it.</summary>
internal sealed class CompareModel : Worker
{
    public static IReadOnlyList<string> AllActions { get; } = ["create", "alter", "rename", "drop"];

    private readonly Pgdt _pgdt;
    private readonly HashSet<string> _excluded = [];
    private readonly HashSet<string> _actions = [.. AllActions];
    private readonly HashSet<string> _closed = [];
    private IReadOnlyList<CompareItem> _items = [];
    private string _search = "";
    private string _summary = "";
    private bool _isBatch;
    private bool _onlyRisks;

    public CompareModel(Pgdt pgdt)
    {
        _pgdt = pgdt;
        _pgdt.Connections.Changed += OnConnectionsChanged;
    }

    public Side? Source { get; private set; }

    public Side? Target { get; private set; }

    public string SourceName => Source?.Name ?? Texts.Get("Choose");

    public string TargetName => Target?.Name ?? Texts.Get("Choose");

    public OptionValues Options { get; private set; } = new();

    /// <summary>What to say about the result: how many Differences, and what PGDT could not compare.</summary>
    public string Notes { get; private set; } = "";

    public IReadOnlyList<CompareItem> Items => _items;

    public IReadOnlyList<CompareGroup> Groups { get; private set; } = [];

    public bool CanChange => !IsBusy;

    public bool CanCompare => !IsBusy && Source is not null && Target is not null;

    public bool CanDeploy => !IsBusy && Target?.Type != Side.ProjectType && _items.Any(item => item.IsSelected);

    public bool CanPublish => CanDeploy && Target?.Connection is not null;

    public bool CanUpdateProject => !IsBusy && Target?.Type == Side.ProjectType && _items.Any(item => item.IsSelected);

    public string Search
    {
        get => _search;
        set => Filter(() => _search = value);
    }

    public bool OnlyRisks
    {
        get => _onlyRisks;
        set => Filter(() => _onlyRisks = value);
    }

    public bool IsShown(string action) => _actions.Contains(action);

    public void Show(string action, bool isShown) => Filter(() => _ = isShown ? _actions.Add(action) : _actions.Remove(action));

    public void SetSides(Side? source, Side? target)
    {
        if (!IsBusy)
        {
            (Source, Target) = (source, target);
            Clear();
        }
    }

    public void SetOption(DatabaseOption option, string value)
    {
        if (IsBusy || Options[option] == value || !option.Accepts(value))
        {
            return;
        }

        Options[option] = value;
        if (option.Scope == OptionScope.Compare)
        {
            // The ids of the list could be wrong.
            Clear();
        }
    }

    /// <summary>Compares, then asks what a deployment of everything would destroy.</summary>
    public async Task<bool> CompareAsync()
    {
        if (!CanCompare)
        {
            return false;
        }

        var (source, target) = (Source!, Target!);
        Clear();
        return await WorkAsync(Texts.Get("Comparing"), async (progress, cancellationToken) =>
        {
            var (sides, passwords) = await _pgdt.SidesAsync(("source", source), ("target", target));
            var result = Pgdt.Check(await _pgdt.RunAsync<CompareResult>(["compare", .. sides, .. Options.ToArguments(OptionScope.Compare), "--with-scripts"], passwords, progress, cancellationToken));
            var risks = result.Unverifiable.Select(value => (value.Element, Risk: new Risk("unverifiable", value.Message))).ToList();
            var summary = result.Summary;
            Notes = _summary = string.Join(Environment.NewLine, new[]
            {
                result.Differences.Count == 0 ? Texts.Get("SameStructure") : Texts.Get("CompareSummary", summary.Create, summary.Alter, summary.Rename, summary.Drop),
            }.Concat(result.Unverifiable.Take(5).Select(value => value.Message)).Concat(result.Unverifiable.Count > 5 ? [Texts.Get("NotComparable", result.Unverifiable.Count)] : []));
            // Everything starts selected, except what destroys something.
            SetItems(result.Differences, risks, difference => difference.Kind != "drop" && !_excluded.Contains(difference.Id));
            if (result.Differences.Count > 0 && target.Type != Side.ProjectType)
            {
                Say(Texts.Get("LookingForRisks"));
                // Only the plan knows what destroys data.
                var report = Pgdt.Check(await _pgdt.RunAsync<ReportResult>(
                    ["report", .. sides, .. Options.ToArguments(OptionScope.Compare, OptionScope.Deploy), "--drop-objects-not-in-source"], passwords, progress, cancellationToken));
                foreach (var step in report.Steps.Where(step => step.Element is not null))
                {
                    if (step.DataLoss is { } loss)
                    {
                        risks.Add((step.Element!, new("dataLoss", loss.Message)));
                    }

                    if (step.NonTransactional)
                    {
                        risks.Add((step.Element!, new("nonTransactional", step.Message)));
                    }
                }

                var selected = SelectedIds();
                SetItems(result.Differences, risks, difference => selected.Contains(difference.Id));
            }
        });
    }

    /// <summary>What to publish: the selected Differences.</summary>
    public PublishModel Publish()
    {
        var options = Options.Copy();
        // pgdt keeps what only the target has, unless someone asks: the person did, one by one.
        options[DatabaseOption.All.Single(option => option.Name == "dropObjectsNotInSource")] =
            _items.Any(item => item is { IsSelected: true, Difference.Kind: "drop" }) ? "true" : "false";
        return new(_pgdt, Source!, Target, options, SelectedIds());
    }

    /// <summary>Opens the script of the selected Differences.</summary>
    public async Task WriteScriptAsync()
    {
        if (CanDeploy)
        {
            using var publication = Publish();
            await WorkAsync(Texts.Get("WritingScript"), async (progress, cancellationToken) =>
            {
                using var stop = cancellationToken.Register(publication.Cancel);
                await publication.WriteScriptAsync();
                Error = publication.Error;
                Notes = string.Join(Environment.NewLine, new[] { publication.Outcome, _summary }.Where(text => !string.IsNullOrEmpty(text)));
            });
        }
    }

    /// <summary>Changes the files of the project that is the target.</summary>
    /// <param name="confirm">Shows the files to a person, who agrees or not.</param>
    /// <returns>Whether files changed.</returns>
    public async Task<bool> UpdateProjectAsync(Func<IReadOnlyList<FileChange>, Task<bool>> confirm)
    {
        if (!CanUpdateProject)
        {
            return false;
        }

        var isDone = false;
        await WorkAsync(Texts.Get("ChangingProject"), async (progress, cancellationToken) =>
        {
            var (source, passwords) = await _pgdt.SidesAsync(("source", Source!));
            using var folder = new TemporaryFolder();
            string[] arguments = ["update-project", "--project", Target!.Path, .. source, .. Options.ToArguments(OptionScope.Compare), "--selection-file", folder.WriteSelection(SelectedIds())];
            var files = Pgdt.Check(await _pgdt.RunAsync<FilesResult>([.. arguments, "--dry-run"], passwords, progress, cancellationToken)).Files;
            if (files.Count == 0)
            {
                Notes = Texts.Get("NoFileToChange");
            }
            else if (await confirm(files))
            {
                // Nobody stops it in the middle of the files.
                Pgdt.Check(await _pgdt.RunAsync<FilesResult>([.. arguments, "--yes"], passwords, progress, CancellationToken.None));
                isDone = true;
            }
        });
        return isDone;
    }

    /// <summary>Writes a file *.pgcompare.json.</summary>
    public void Save(string file) => File.WriteAllText(file, new CompareSession(Source, Target, Options, _excluded).Write(file));

    /// <summary>Reads a file *.pgcompare.json.</summary>
    /// <returns>Whether it is one.</returns>
    public bool Load(string file)
    {
        if (IsBusy || CompareSession.Read(file, File.ReadAllText(file), _pgdt.Connections) is not { } session)
        {
            return false;
        }

        (Source, Target, Options) = (session.Source, session.Target, session.Options);
        _excluded.Clear();
        _excluded.UnionWith(session.Excluded);
        Clear();
        return true;
    }

    /// <summary>Forgets the connections, when nobody sees the comparison any more.</summary>
    public void Close()
    {
        Cancel();
        _pgdt.Connections.Changed -= OnConnectionsChanged;
    }

    private HashSet<string> SelectedIds() => [.. _items.Where(item => item.IsSelected).Select(item => item.Difference.Id)];

    private void SetItems(IEnumerable<Difference> differences, IEnumerable<(string Element, Risk Risk)> risks, Func<Difference, bool> isSelected)
    {
        var known = risks.ToLookup(risk => risk.Element, risk => risk.Risk);
        _items = [.. differences.Select(difference => new CompareItem(difference, known, isSelected(difference), OnSelected))];
        Group();
    }

    private void OnSelected(CompareItem item, bool isSelected)
    {
        _ = isSelected ? _excluded.Remove(item.Difference.Id) : _excluded.Add(item.Difference.Id);
        if (!_isBatch)
        {
            Groups.FirstOrDefault(group => group.Key == item.Kind + " " + item.Schema)?.Refresh();
            Changed();
        }
    }

    /// <summary>Selects all the Differences of a group: the window reads everything once, and not for each of them.</summary>
    private void OnGroupSelected(CompareGroup group, bool isSelected)
    {
        _isBatch = true;
        foreach (var item in group.Items)
        {
            item.IsSelected = isSelected;
        }

        _isBatch = false;
        group.Refresh();
        Changed();
    }

    private void Filter(Action change)
    {
        change();
        Group();
    }

    private void Group()
    {
        _closed.ExceptWith(Groups.Where(group => group.IsExpanded).Select(group => group.Key));
        _closed.UnionWith(Groups.Where(group => !group.IsExpanded).Select(group => group.Key));
        Groups = CompareGroup.Of(_items, _search, _actions, _onlyRisks, OnGroupSelected);
        foreach (var group in Groups)
        {
            group.IsExpanded = !_closed.Contains(group.Key);
        }

        Changed();
    }

    /// <summary>A result is about the old server, when a person changes or deletes its connection.</summary>
    private void OnConnectionsChanged()
    {
        var (source, target) = (Now(Source), Now(Target));
        if ((source, target) != (Source, Target))
        {
            Cancel();
            (Source, Target) = (source, target);
            Clear();
        }

        Side? Now(Side? side) => side?.Connection is not { } old ? side : _pgdt.Connections.Find(old.Id) is { } connection ? Side.Of(connection) : null;
    }

    /// <summary>The result is about something else now.</summary>
    private void Clear()
    {
        (Notes, _summary, Error) = ("", "", null);
        SetItems([], [], _ => false);
    }
}
