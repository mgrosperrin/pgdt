using System.Collections.Concurrent;
using System.ComponentModel.Composition;
using Microsoft.VisualStudio.ProjectSystem;
using Microsoft.VisualStudio.Shell;

namespace PGDT.VisualStudio.Editor;

/// <summary>
/// The database projects of the solution. Only their scripts are for the language server: other .sql files of the solution
/// can be for another database, and another extension takes care of them.
/// </summary>
internal static class OpenProjects
{
    // With the scripts that are not in the folder of the project.
    private static readonly ConcurrentDictionary<string, IReadOnlyCollection<string>> Projects = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, bool> Others = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A project was opened (<see langword="true"/>) or closed. It gives its file.</summary>
    public static event Action<string, bool>? Changed;

    /// <summary>Other files are scripts of ours now.</summary>
    public static event Action? ScriptsChanged;

    /// <summary>The files of the projects.</summary>
    public static ICollection<string> Files => Projects.Keys;

    /// <summary>
    /// Whether a file is a script of one of our projects: in its folder, as a project takes them all, or a link. This does not
    /// read the disk.
    /// </summary>
    public static bool HasScript(string path) =>
        string.Equals(Path.GetExtension(path), ".sql", StringComparison.OrdinalIgnoreCase)
        && (Others.ContainsKey(path) || Projects.Any(project => IsIn(path, Path.GetDirectoryName(project.Key)!) || project.Value.Contains(path, StringComparer.OrdinalIgnoreCase)));

    /// <summary>Adds a script that is in no project, such as one of a Package.</summary>
    public static void AddScript(string path) => Others[path] = true;

    private static bool IsIn(string path, string folder) => path.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void Add(string project)
    {
        if (Projects.TryAdd(project, []))
        {
            Changed?.Invoke(project, true);
            ScriptsChanged?.Invoke();
        }
    }

    private static void Remove(string project)
    {
        if (Projects.TryRemove(project, out _))
        {
            Changed?.Invoke(project, false);
            ScriptsChanged?.Invoke();
        }
    }

    /// <summary>Says when a project of ours opens and closes, and which scripts it takes from other folders.</summary>
    [method: ImportingConstructor]
    internal sealed class Listener(UnconfiguredProject project)
    {
        [ProjectAutoLoad(startAfter: ProjectLoadCheckpoint.ProjectInitialCapabilitiesEstablished)]
        [AppliesTo(PgdtPackage.Capability)]
        public Task StartAsync()
        {
            project.ProjectUnloading += (_, _) =>
            {
                Remove(project.FullPath);
                return Task.CompletedTask;
            };
            project.ProjectRenamed += (_, renamed) =>
            {
                Remove(renamed.OldFullPath);
                Add(renamed.NewFullPath);
                return Task.CompletedTask;
            };
            Add(project.FullPath);
            FollowLinksAsync().FileAndForget("pgdt/links");
            return Task.CompletedTask;
        }

        private async Task FollowLinksAsync()
        {
            if (await project.GetSuggestedConfiguredProjectAsync() is not { } configured)
            {
                return;
            }

            configured.ProjectChanged += (_, _) => ReadLinksAsync(configured).FileAndForget("pgdt/links");
            await ReadLinksAsync(configured);
        }

        private async Task ReadLinksAsync(ConfiguredProject configured)
        {
            if (configured.Services.SourceItems is not { } items)
            {
                return;
            }

            var (path, folder) = (project.FullPath, Path.GetDirectoryName(project.FullPath)!);
            string[] links = [.. (await items.GetItemsAsync()).Select(item => item.EvaluatedIncludeAsFullPath).Where(file => !IsIn(file, folder))];
            if (Projects.TryGetValue(path, out var known) && !new HashSet<string>(known, StringComparer.OrdinalIgnoreCase).SetEquals(links) && Projects.TryUpdate(path, links, known))
            {
                ScriptsChanged?.Invoke();
            }
        }
    }
}
