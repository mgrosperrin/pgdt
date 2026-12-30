using System.Collections.Immutable;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Elements;
using PGDT.Package;
using PGDT.Text;

namespace PGDT.LanguageServer;

/// <summary>Where a project is in its life.</summary>
internal enum ProjectState
{
    /// <summary>MSBuild or the disk is being read.</summary>
    Loading,

    /// <summary>It can answer.</summary>
    Ready,

    /// <summary>MSBuild refuses it.</summary>
    Failed,
}

/// <summary>What happened to a file on the disk.</summary>
internal enum FileChange
{
    Created = 1,
    Changed = 2,
    Deleted = 3,
}

/// <summary>What everyone can see of a project.</summary>
/// <param name="Path">The complete path of the project file.</param>
/// <param name="Name">The name of the Package, or of the file before it is known.</param>
/// <param name="State">What it does.</param>
/// <param name="Problem">Why it cannot be used.</param>
internal sealed record ProjectSummary(string Path, string Name, ProjectState State, Message? Problem);

/// <summary>
/// The projects and the open documents. It has no language and knows no client: several sessions can use one. A change is
/// written at once, and computed a little later; the work that it makes useless is cancelled.
/// </summary>
internal sealed class Workspace : IAsyncDisposable
{
    /// <summary>PGDT0030: MSBuild cannot evaluate a project.</summary>
    public static readonly DiagnosticDescriptor UnreadableProject = new("PGDT0030", DiagnosticSeverity.Error);

    private static readonly HashSet<string> SkippedFolders = new(["bin", "obj", "artifacts", "node_modules"], StringComparer.OrdinalIgnoreCase);

    private readonly object _gate = new();
    private readonly SortedDictionary<string, Project> _projects = new(FilePath.Comparer);

    // Several sessions can show the same document. The one that changed it last is at the end.
    private readonly Dictionary<string, List<(object Owner, SourceText Text)>> _open = new(FilePath.Comparer);
    private readonly CancellationTokenSource _stopping = new();
    private readonly IProjectEvaluator _evaluator;
    private readonly Action<string> _log;
    private readonly TimeSpan _delay;
    private readonly HashSet<Task> _work = [];
    private long _version;

    /// <summary>Creates a workspace without projects.</summary>
    /// <param name="evaluator">Knows what a project has.</param>
    /// <param name="log">Gets what happens, without any script.</param>
    /// <param name="delay">How long to wait after a change, in case another one follows.</param>
    public Workspace(IProjectEvaluator evaluator, Action<string> log, TimeSpan? delay = null) =>
        (_evaluator, _log, _delay) = (evaluator, log, delay ?? TimeSpan.FromMilliseconds(50));

    /// <summary>The Diagnostics of a project may have changed.</summary>
    public event Action<ProjectSnapshot>? Compiled;

    /// <summary>A project was found, read again, or cannot be read.</summary>
    public event Action<ProjectSummary>? ProjectChanged;

    /// <summary>A project is not there any more.</summary>
    public event Action<string>? ProjectRemoved;

    /// <summary>All the projects, sorted by path.</summary>
    public ImmutableArray<ProjectSummary> Projects
    {
        get
        {
            lock (_gate)
            {
                return [.. _projects.Values.Select(project => project.Summary)];
            }
        }
    }

    /// <summary>Opens the projects of a folder and of the folders in it, or one project.</summary>
    public void AddFolder(string folder)
    {
        foreach (var path in IsProject(folder) ? [folder] : FindProjects(folder))
        {
            AddProject(path);
        }
    }

    /// <summary>Forgets the projects of a folder, or one project.</summary>
    public void RemoveFolder(string folder)
    {
        if (IsProject(folder))
        {
            RemoveProject(folder);
            return;
        }

        var prefix = folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var project in Projects.Where(project => FilePath.Comparer.Equals(project.Path[..Math.Min(prefix.Length, project.Path.Length)], prefix)))
        {
            RemoveProject(project.Path);
        }
    }

    /// <summary>An editor shows a document: what it says wins over the disk.</summary>
    /// <param name="path">Its complete path.</param>
    /// <param name="text">What it says.</param>
    /// <param name="owner">Who shows it.</param>
    public void Open(string path, string text, object owner) => SetOpenText(path, SourceText.From(text), owner);

    /// <summary>The user changes an open document.</summary>
    /// <param name="path">Its complete path.</param>
    /// <param name="edit">Gives the new text from the old one, as this owner sees it.</param>
    /// <param name="owner">Who shows it. A document that it did not open does not change.</param>
    public void Change(string path, Func<SourceText, string> edit, object owner)
    {
        SourceText? before;
        lock (_gate)
        {
            before = _open.GetValueOrDefault(path)?.Find(item => item.Owner == owner).Text;
        }

        if (before is not null)
        {
            SetOpenText(path, SourceText.From(edit(before)), owner);
        }
    }

    /// <summary>The editor closes a document: the disk is right again, unless someone else shows it.</summary>
    public void Close(string path, object owner)
    {
        SourceText? other;
        lock (_gate)
        {
            if (!_open.TryGetValue(path, out var texts) || texts.RemoveAll(item => item.Owner == owner) == 0)
            {
                return;
            }

            other = OpenTextOf(path);
            if (other is null)
            {
                _open.Remove(path);
            }
        }

        if (other is not null)
        {
            SetText(path, other);
        }
        else
        {
            ReadAgain(path);
        }
    }

    /// <summary>Someone leaves: its documents are closed.</summary>
    public void CloseAll(object owner)
    {
        string[] paths;
        lock (_gate)
        {
            paths = [.. _open.Where(item => item.Value.Exists(text => text.Owner == owner)).Select(item => item.Key)];
        }

        foreach (var path in paths)
        {
            Close(path, owner);
        }
    }

    /// <summary>What a session shows of a document, or what is on the disk.</summary>
    public SourceText? TextOf(string path, object owner)
    {
        lock (_gate)
        {
            if (_open.GetValueOrDefault(path)?.Find(item => item.Owner == owner).Text is { } text)
            {
                return text;
            }
        }

        return ReadText(path);
    }

    /// <summary>Whether a project is still there.</summary>
    public bool Has(string project)
    {
        lock (_gate)
        {
            return _projects.ContainsKey(project);
        }
    }

    /// <summary>Something else than the user changed files.</summary>
    public void FilesChanged(IEnumerable<(string Path, FileChange Change)> changes)
    {
        var (evaluated, loaded) = (new HashSet<Project>(), new HashSet<Project>());
        foreach (var (path, change) in changes)
        {
            var extension = Path.GetExtension(path).ToUpperInvariant();
            if (extension == ".PGPROJ")
            {
                if (change == FileChange.Deleted)
                {
                    RemoveProject(path);
                }
                else if (AddProject(path) is { } known)
                {
                    evaluated.Add(known);
                }

                continue;
            }

            lock (_gate)
            {
                // These files can change what any project below them means.
                if (extension is ".PROPS" or ".TARGETS" || string.Equals(Path.GetFileName(path), "global.json", StringComparison.OrdinalIgnoreCase))
                {
                    if (!IsGenerated(path))
                    {
                        evaluated.UnionWith(_projects.Values);
                    }
                }
                else if (extension == ".SQL" && change != FileChange.Changed)
                {
                    // Only the patterns of the project say whether the file is in it. One that is loading may have looked before.
                    evaluated.UnionWith(_projects.Values.Where(project => project.State == ProjectState.Loading || project.Files.ContainsKey(path) == (change == FileChange.Deleted)));
                }
                else if (string.Equals(Path.GetFileName(path), "project.assets.json", StringComparison.OrdinalIgnoreCase))
                {
                    // Someone else restored the NuGet packages.
                    evaluated.UnionWith(_projects.Values.Where(project => FilePath.Comparer.Equals(Path.GetDirectoryName(Path.GetDirectoryName(path)), Path.GetDirectoryName(project.Path)) && project.EvaluatedAt < File.GetLastWriteTimeUtc(path)));
                }
                else if (extension != ".SQL")
                {
                    // As for a script, the project says whether it has a new refactorlog.
                    if (change != FileChange.Changed && path.EndsWith(".refactorlog.json", StringComparison.OrdinalIgnoreCase))
                    {
                        evaluated.UnionWith(_projects.Values.Where(project => IsIn(path, Path.GetDirectoryName(project.Path)!)));
                    }

                    loaded.UnionWith(_projects.Values.Where(project => project.Uses(path)));

                    // A folder that goes takes its files with it.
                    if (change == FileChange.Deleted)
                    {
                        evaluated.UnionWith(_projects.Values.Where(project => project.Files.Keys.Any(file => IsIn(file, path))));
                    }
                }
            }

            // To save, a program can also write a new file in the place of the old one.
            if (extension == ".SQL" && change != FileChange.Deleted)
            {
                ReadAgain(path);
            }
            else if (extension != ".SQL" && change == FileChange.Deleted)
            {
                RemoveFolder(path);
            }
        }

        foreach (var project in evaluated)
        {
            Load(project, evaluate: true);
        }

        foreach (var project in loaded.Except(evaluated))
        {
            Load(project, evaluate: false);
        }

        static bool IsIn(string file, string folder) => file.Length > folder.Length && file[folder.Length] == Path.DirectorySeparatorChar && FilePath.Comparer.Equals(file[..folder.Length], folder);

        static bool IsGenerated(string path) => path.Replace('\\', '/').Split('/').Contains("obj", StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A project with all the changes of the documents so far, or <see langword="null"/> when it could never be read. While
    /// MSBuild reads it again, or cannot, it is as before.
    /// </summary>
    public async Task<ProjectSnapshot?> FindAsync(string project, CancellationToken cancellationToken)
    {
        Project? found;
        lock (_gate)
        {
            found = _projects.GetValueOrDefault(project);
        }

        return found is null ? null : await LastSnapshotAsync(found, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// All the projects that could be read, with all the changes of the documents so far. While MSBuild reads one again,
    /// it is as before: this can take seconds.
    /// </summary>
    public async Task<ImmutableArray<ProjectSnapshot>> AllAsync(CancellationToken cancellationToken)
    {
        Project[] all;
        lock (_gate)
        {
            all = [.. _projects.Values];
        }

        return [.. (await Task.WhenAll(all.Select(project => LastSnapshotAsync(project, cancellationToken))).ConfigureAwait(false)).OfType<ProjectSnapshot>()];
    }

    /// <summary>
    /// A file with its text of now, and the project as it was last understood: what helps to write cannot wait for a
    /// compilation at each key. The first time, this waits for the project.
    /// </summary>
    public async Task<(ProjectSnapshot Project, string File, SourceText Text)?> LatestAsync(string path, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_projects.Values.FirstOrDefault(project => project.Snapshot is not null && project.Files.ContainsKey(path)) is { } known)
            {
                return (known.Snapshot!, known.Files[path], OpenTextOf(path) ?? known.Snapshot!.Compilation.GetText(known.Files[path]) ?? SourceText.From(""));
            }
        }

        return (await AllAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(project => project.FileOf(path) is not null) is { } snapshot
            ? (snapshot, snapshot.FileOf(path)!, snapshot.Compilation.GetText(snapshot.FileOf(path)!) ?? SourceText.From("")) : null;
    }

    /// <summary>Whether an open document of a project says something else than the disk.</summary>
    public bool HasUnsavedText(ProjectSnapshot project)
    {
        lock (_gate)
        {
            return _projects.GetValueOrDefault(project.Path)?.Files.Keys
                .Any(path => OpenTextOf(path) is { } text && (!File.Exists(path) || !IsOnDisk(path, text))) == true;
        }

        static bool IsOnDisk(string path, SourceText text) => ReadText(path)?.Text == text.Text;
    }

    /// <summary>Waits until nothing is left to compute.</summary>
    public async Task IdleAsync()
    {
        while (true)
        {
            Task[] work;
            lock (_gate)
            {
                work = [.. _work];
            }

            if (work.Length == 0)
            {
                return;
            }

            await Task.WhenAll(work).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        await IdleAsync().ConfigureAwait(false);
        _stopping.Dispose();
    }

    private static bool IsProject(string path) => path.EndsWith(".pgproj", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> FindProjects(string folder)
    {
        var waiting = new Stack<string>([folder]);
        while (waiting.TryPop(out var current))
        {
            string[] files, folders;
            try
            {
                files = Directory.GetFiles(current, "*.pgproj");
                folders = Directory.GetDirectories(current);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                yield return Path.GetFullPath(file);
            }

            foreach (var child in folders.Where(child => Path.GetFileName(child) is var name && !name.StartsWith('.') && !SkippedFolders.Contains(name) && new DirectoryInfo(child).LinkTarget is null))
            {
                waiting.Push(child);
            }
        }
    }

    /// <summary>Adds a project and starts to read it.</summary>
    /// <returns>The project when it was there already.</returns>
    private Project? AddProject(string path)
    {
        Project project;
        lock (_gate)
        {
            if (_projects.TryGetValue(path, out var known))
            {
                return known;
            }

            _projects.Add(path, project = new(path));
        }

        Load(project, evaluate: true);
        return null;
    }

    private void RemoveProject(string path)
    {
        lock (_gate)
        {
            if (!_projects.Remove(path, out var project))
            {
                return;
            }

            project.Stop();
        }

        ProjectRemoved?.Invoke(path);
        RefreshUsersOf(path);
    }

    /// <summary>Reads a project again, with MSBuild or only from the disk.</summary>
    /// <param name="project">The project.</param>
    /// <param name="evaluate">Whether what the project has may be another list. Otherwise an evaluation that is not finished goes on.</param>
    private void Load(Project project, bool evaluate)
    {
        lock (_gate)
        {
            if (_stopping.IsCancellationRequested || (_projects.GetValueOrDefault(project.Path) != project))
            {
                return;
            }

            project.StopLoading();
            project.Loading = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
            project.State = ProjectState.Loading;
            project.Touched.Clear();
            var token = project.Loading.Token;
            if (evaluate || project.Evaluated is null or { IsCanceled: true } or { IsFaulted: true })
            {
                project.StopEvaluating();
                project.Evaluating = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
                var evaluating = project.Evaluating.Token;
                project.Evaluated = Task.Run(() => EvaluateAsync(project, evaluating), evaluating);
            }

            var evaluated = project.Evaluated;
            project.Loaded = Task.Run(() => LoadAsync(project, evaluated, token), token);
            Track(FinishAsync(project.Loaded, token));
        }

        ProjectChanged?.Invoke(project.Summary);

        async Task FinishAsync(Task<bool> loaded, CancellationToken token)
        {
            try
            {
                var isLoaded = await loaded.ConfigureAwait(false);
                ProjectChanged?.Invoke(project.Summary);
                if (isLoaded)
                {
                    CatchUp(project);
                }

                if (evaluate)
                {
                    // It can have been what closed a cycle.
                    Project[] others;
                    lock (_gate)
                    {
                        others = [.. _projects.Values.Where(other => other != project && other.HasCycle && other.State != ProjectState.Loading)];
                    }

                    foreach (var other in others)
                    {
                        Load(other, evaluate: false);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Another load takes its place.
            }
        }
    }

    /// <summary>What changed while a project was loading: it read some of it before.</summary>
    private void CatchUp(Project project)
    {
        string[] touched;
        bool isOutdated;
        lock (_gate)
        {
            touched = [.. project.Touched];
            project.Touched.Clear();
            isOutdated = project.Packages.Values.Any(package => !_projects.ContainsKey(package.Project)) || _projects.Values.Any(other => other is { State: ProjectState.Ready, Snapshot: { } snapshot } && NeedsAgain(project, other.Path, snapshot));
        }

        if (isOutdated)
        {
            Load(project, evaluate: false);
            return;
        }

        Schedule(project, TimeSpan.Zero);
        foreach (var path in touched)
        {
            ReadAgain(path);
        }
    }

    private async Task<(BuildManifest? Manifest, ImmutableArray<Diagnostic> Diagnostics, Message? Problem)> EvaluateAsync(Project project, CancellationToken cancellationToken)
    {
        var start = Environment.TickCount64;
        var evaluation = await _evaluator.EvaluateAsync(project.Path, cancellationToken).ConfigureAwait(false);
        _log($"evaluated {project.Path} in {Environment.TickCount64 - start} ms");
        if (evaluation.ManifestPath is null)
        {
            return (null, [], evaluation.Problem);
        }

        var problems = new DiagnosticBag();
        var manifest = BuildManifest.Read(evaluation.ManifestPath, evaluation.ManifestPath, problems);
        lock (_gate)
        {
            project.EvaluatedAt = DateTime.UtcNow;
        }

        return (manifest, problems.ToImmutable(), manifest is null ? problems.ToImmutable()[0].Message : null);
    }

    /// <summary>Reads the files and the references of a project.</summary>
    private async Task<bool> LoadAsync(Project project, Task<(BuildManifest? Manifest, ImmutableArray<Diagnostic> Diagnostics, Message? Problem)> evaluated, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadAsync(project, evaluated, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // One project that cannot be read must not stop the others.
            _log($"cannot read {project.Path}: {exception.GetType()}{Environment.NewLine}{exception.StackTrace}");
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (project.State, project.Problem) = (ProjectState.Failed, LanguageServerMessages.ProjectInternal(exception.GetType().ToString()));
            }

            return false;
        }
    }

    private async Task<bool> ReadAsync(Project project, Task<(BuildManifest? Manifest, ImmutableArray<Diagnostic> Diagnostics, Message? Problem)> evaluated, CancellationToken cancellationToken)
    {
        var (manifest, diagnostics, problem) = await evaluated.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (manifest is null)
        {
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (project.State, project.Problem) = (ProjectState.Failed, problem);
            }

            return false;
        }

        var (packages, skipped) = await FindPackagesAsync(project, manifest, cancellationToken).ConfigureAwait(false);
        var start = Environment.TickCount64;
        var problems = new DiagnosticBag();
        problems.AddRange(diagnostics);
        var loaded = manifest.Load(ElementKinds.All, problems, path => packages.GetValueOrDefault(path)?.Content, cancellationToken);
        var files = manifest.ScriptPaths.Where(path => loaded.Compilation.GetText(path) is not null).DistinctBy(path => Path.GetFullPath(path, manifest.Directory), FilePath.Comparer)
            .ToDictionary(path => Path.GetFullPath(path, manifest.Directory), path => path, FilePath.Comparer);
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var compilation = loaded.Compilation;
            foreach (var (path, file) in files)
            {
                if (OpenTextOf(path) is { } text)
                {
                    compilation = compilation.WithChangedFile(file, text);
                }
            }

            project.Files = files;
            project.Packages = packages;
            project.Skipped = skipped;
            project.Content = new(manifest, loaded, problems.ToImmutable(manifest.Options.Diagnostics));
            project.Compilation = compilation;
            project.Snapshot = null;
            (project.State, project.Problem) = (ProjectState.Ready, null);
        }

        _log($"read {project.Path} in {Environment.TickCount64 - start} ms, {files.Count} files");
        return true;
    }

    /// <summary>The Packages of the projects that are here, as their scripts are now, and not as the last build wrote them.</summary>
    private async Task<(ImmutableDictionary<string, LivePackage> Packages, ImmutableHashSet<string> Skipped)> FindPackagesAsync(Project project, BuildManifest manifest, CancellationToken cancellationToken)
    {
        var result = ImmutableDictionary.CreateBuilder<string, LivePackage>(FilePath.Comparer);
        var skipped = ImmutableHashSet.CreateBuilder<string>(FilePath.Comparer);
        if (manifest.PackagePaths.IsEmpty)
        {
            return (result.ToImmutable(), skipped.ToImmutable());
        }

        Project[] others;
        lock (_gate)
        {
            others = [.. _projects.Values.Where(other => other != project)];
        }

        foreach (var other in others)
        {
            if (await ManifestOf(other).ConfigureAwait(false) is not { } used || Array.Find([.. manifest.PackagePaths], path => IsOutputOf(path, used)) is not { } package)
            {
                continue;
            }

            if (await DependsOnAsync(used, manifest, [], others).ConfigureAwait(false))
            {
                skipped.Add(other.Path);
                continue;
            }

            ProjectSnapshot? snapshot = null;
            try
            {
                snapshot = await SnapshotAsync(other, cancellationToken).ConfigureAwait(false);
                if (snapshot is not null)
                {
                    result[package] = new(other.Path, snapshot.Model, PackageWriter.Write(snapshot.Loaded.ToPackage(snapshot.Result)));
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The Package of the last build is better than nothing.
                _log($"cannot use {other.Path}: {exception.GetType()}{Environment.NewLine}{exception.StackTrace}");
                if (snapshot is not null)
                {
                    result[package] = new(other.Path, snapshot.Model, null);
                }
            }
        }

        return (result.ToImmutable(), skipped.ToImmutable());

        async Task<BuildManifest?> ManifestOf(Project other)
        {
            var evaluated = other.Evaluated;
            try
            {
                return evaluated is null ? null : (await evaluated.WaitAsync(cancellationToken).ConfigureAwait(false)).Manifest;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // It is evaluated again, or cannot be.
                return null;
            }
        }

        // MSBuild refuses a cycle, but the user can be writing one: nobody must wait for ever.
        async Task<bool> DependsOnAsync(BuildManifest from, BuildManifest to, HashSet<BuildManifest> seen, Project[] all)
        {
            if (!seen.Add(from))
            {
                return false;
            }

            if (from.PackagePaths.Any(path => IsOutputOf(path, to)))
            {
                return true;
            }

            foreach (var other in all)
            {
                if (await ManifestOf(other).ConfigureAwait(false) is { } next && from.PackagePaths.Any(path => IsOutputOf(path, next)) && await DependsOnAsync(next, to, seen, all).ConfigureAwait(false))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>MSBuild gives the Package in the folder of the build, and the manifest the one in obj, with the same name.</summary>
    private static bool IsOutputOf(string package, BuildManifest manifest) =>
        FilePath.Comparer.Equals(Path.GetFileName(package), Path.GetFileName(manifest.OutputPath))
        && Path.GetRelativePath(manifest.Directory, package) is var relative && !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);

    /// <summary>What the last editor that changed a document shows. Call it with the gate.</summary>
    private SourceText? OpenTextOf(string path) => _open.GetValueOrDefault(path) is [.., var (_, text)] ? text : null;

    private void SetOpenText(string path, SourceText text, object owner)
    {
        lock (_gate)
        {
            if (!_open.TryGetValue(path, out var texts))
            {
                _open.Add(path, texts = []);
            }

            texts.RemoveAll(item => item.Owner == owner);
            texts.Add((owner, text));
        }

        SetText(path, text);
    }

    /// <summary>Gives a file of the projects another text.</summary>
    private void SetText(string path, SourceText text)
    {
        List<Project> changed = [];
        lock (_gate)
        {
            foreach (var project in _projects.Values)
            {
                if (project.Compilation is { } compilation && project.Files.TryGetValue(path, out var file) && compilation.GetText(file)?.Text != text.Text)
                {
                    project.Compilation = compilation.WithChangedFile(file, text);
                    changed.Add(project);
                }
            }
        }

        foreach (var project in changed)
        {
            Schedule(project, _delay);
        }
    }

    private void ReadAgain(string path)
    {
        lock (_gate)
        {
            // It is not known yet which files it has.
            foreach (var project in _projects.Values.Where(project => project.State == ProjectState.Loading))
            {
                project.Touched.Add(path);
            }

            if (_open.ContainsKey(path) || !_projects.Values.Any(project => project.Files.ContainsKey(path)))
            {
                return;
            }
        }

        if (ReadText(path) is { } text)
        {
            SetText(path, text);
        }
    }

    private static SourceText? ReadText(string path)
    {
        try
        {
            return SourceText.FromBytes(File.ReadAllBytes(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidSourceEncodingException)
        {
            return null;
        }
    }

    /// <summary>Computes a project after a while, unless it changes again.</summary>
    private void Schedule(Project project, TimeSpan delay)
    {
        lock (_gate)
        {
            if (_stopping.IsCancellationRequested)
            {
                return;
            }

            project.StopComputing();
            project.Computing = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
            var token = project.Computing.Token;
            Track(Task.Run(() => ComputeAsync(token), CancellationToken.None));
        }

        async Task ComputeAsync(CancellationToken token)
        {
            try
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
                lock (_gate)
                {
                    // What is wrong with the project file is the only news.
                    if (project.State == ProjectState.Failed)
                    {
                        return;
                    }
                }

                if (await LastSnapshotAsync(project, token).ConfigureAwait(false) is { } snapshot)
                {
                    token.ThrowIfCancellationRequested();
                    Compiled?.Invoke(snapshot);
                    RefreshUsersOf(project.Path, snapshot);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // A newer change does the work.
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A script that breaks the compiler must not stop the others.
                _log($"cannot compile {project.Path}: {exception.GetType()}{Environment.NewLine}{exception.StackTrace}");
            }
        }
    }

    /// <summary>Reads again the projects that use another one, when it does not give the same as before.</summary>
    private void RefreshUsersOf(string path, ProjectSnapshot? snapshot = null)
    {
        Project[] users;
        lock (_gate)
        {
            // One that is loading looks at the end.
            users = [.. _projects.Values.Where(project => project.State != ProjectState.Loading && NeedsAgain(project, path, snapshot))];
        }

        foreach (var user in users)
        {
            Load(user, evaluate: false);
        }
    }

    /// <summary>Whether a project uses another one as it was before.</summary>
    private static bool NeedsAgain(Project project, string path, ProjectSnapshot? snapshot) =>
        !FilePath.Comparer.Equals(project.Path, path) && (project.Packages.Values.FirstOrDefault(package => FilePath.Comparer.Equals(package.Project, path)) is { } used
            ? snapshot is null || !snapshot.Model.Equals(used.Model)
            : snapshot is not null && project.Content?.Manifest.PackagePaths.Any(package => IsOutputOf(package, snapshot.Manifest)) == true && !project.Skipped.Contains(path));

    /// <summary>A project, as it was before when it is read again or cannot be read now. Only the first time waits.</summary>
    private async Task<ProjectSnapshot?> LastSnapshotAsync(Project project, CancellationToken cancellationToken)
    {
        bool isKnown;
        lock (_gate)
        {
            isKnown = project.State != ProjectState.Ready && project.Content is not null;
        }

        try
        {
            return isKnown ? await ComputeAsync(project, cancellationToken).ConfigureAwait(false) : await SnapshotAsync(project, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A script that breaks the compiler must not stop the others.
            _log($"cannot compile {project.Path}: {exception.GetType()}{Environment.NewLine}{exception.StackTrace}");
            lock (_gate)
            {
                return project.Snapshot;
            }
        }
    }

    private async Task<ProjectSnapshot?> SnapshotAsync(Project project, CancellationToken cancellationToken)
    {
        while (true)
        {
            var loaded = project.Loaded;
            try
            {
                if (loaded is null || !await loaded.WaitAsync(cancellationToken).ConfigureAwait(false))
                {
                    return null;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // The project is read again, or was removed.
                lock (_gate)
                {
                    if (project.Loaded == loaded)
                    {
                        return null;
                    }
                }

                continue;
            }

            return await ComputeAsync(project, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Compiles what is known of a project.</summary>
    private async Task<ProjectSnapshot> ComputeAsync(Project project, CancellationToken cancellationToken)
    {
        ProjectContent content;
        ProjectCompilation compilation;
        Dictionary<string, string> files;
        long version;
        lock (_gate)
        {
            if (project.Snapshot is { } known && known.Compilation == project.Compilation)
            {
                return known;
            }

            (content, compilation, files, version) = (project.Content!, project.Compilation!, project.Files, ++_version);
        }

        var result = await Task.Run(() => compilation.GetResult(cancellationToken), cancellationToken).ConfigureAwait(false);
        var snapshot = new ProjectSnapshot(project.Path, content.Manifest, content.Loaded, content.Diagnostics, compilation, result, files, version);
        lock (_gate)
        {
            if (project.Snapshot is { } known && known.Compilation == compilation)
            {
                return known;
            }

            if (project.Compilation == compilation)
            {
                project.Snapshot = snapshot;
            }
        }

        return snapshot;
    }

    private void Track(Task task)
    {
        lock (_gate)
        {
            _work.Add(task);
        }

        _ = task.ContinueWith(
            _ =>
            {
                lock (_gate)
                {
                    _work.Remove(task);
                }
            },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>What a load gives.</summary>
    private sealed record ProjectContent(BuildManifest Manifest, LoadedProject Loaded, ImmutableArray<Diagnostic> Diagnostics);

    /// <summary>What another project of the workspace gives to one. Without a content, the last build counts.</summary>
    private sealed record LivePackage(string Project, Core.Modeling.Model Model, byte[]? Content);

    /// <summary>A project. The gate of the workspace protects it.</summary>
    private sealed class Project(string path)
    {
        public string Path { get; } = path;

        public ProjectState State { get; set; }

        public Message? Problem { get; set; }

        public Task<(BuildManifest? Manifest, ImmutableArray<Diagnostic> Diagnostics, Message? Problem)>? Evaluated { get; set; }

        /// <summary>Whether there is a compilation.</summary>
        public Task<bool>? Loaded { get; set; }

        /// <summary>When MSBuild finished to look at it.</summary>
        public DateTime EvaluatedAt { get; set; }

        /// <summary>The files that changed since it is loading.</summary>
        public HashSet<string> Touched { get; } = new(FilePath.Comparer);

        public CancellationTokenSource? Evaluating { get; set; }

        public CancellationTokenSource? Loading { get; set; }

        public CancellationTokenSource? Computing { get; set; }

        public ProjectContent? Content { get; set; }

        public ProjectCompilation? Compilation { get; set; }

        public ProjectSnapshot? Snapshot { get; set; }

        /// <summary>From the complete path of each script to the one that the compiler uses.</summary>
        public Dictionary<string, string> Files { get; set; } = new(FilePath.Comparer);

        public ImmutableDictionary<string, LivePackage> Packages { get; set; } = ImmutableDictionary<string, LivePackage>.Empty;

        /// <summary>The projects that it cannot use because they use it.</summary>
        public ImmutableHashSet<string> Skipped { get; set; } = [];

        public bool HasCycle => !Skipped.IsEmpty;

        public ProjectSummary Summary => new(Path, Content?.Manifest.Name ?? System.IO.Path.GetFileNameWithoutExtension(Path), State, Problem);

        /// <summary>Whether another file than a script says what the project is.</summary>
        public bool Uses(string file) => Content is { } content
            && (content.Manifest.PackagePaths.Concat(content.Manifest.RefactorlogPaths.Select(log => System.IO.Path.GetFullPath(log, content.Manifest.Directory))).Contains(file, FilePath.Comparer)
                || string.Equals(System.IO.Path.GetExtension(file), ".json", StringComparison.OrdinalIgnoreCase));

        public void Stop()
        {
            StopEvaluating();
            StopLoading();
            StopComputing();
        }

        public void StopEvaluating() => Evaluating = Stop(Evaluating);

        public void StopLoading() => Loading = Stop(Loading);

        public void StopComputing() => Computing = Stop(Computing);

        // Without Dispose, each one stays known to the source of the workspace.
        private static CancellationTokenSource? Stop(CancellationTokenSource? source)
        {
            source?.Cancel();
            source?.Dispose();
            return null;
        }
    }
}
