using System.ComponentModel;
using System.Diagnostics;
using PGDT.Core.Messages;

namespace PGDT.LanguageServer;

/// <summary>What MSBuild says about a project.</summary>
/// <param name="ManifestPath">The build manifest, or <see langword="null"/>.</param>
/// <param name="Problem">Why there is none.</param>
internal sealed record Evaluation(string? ManifestPath, Message? Problem = null);

/// <summary>Finds what a project has.</summary>
internal interface IProjectEvaluator
{
    /// <summary>Evaluates a project file.</summary>
    Task<Evaluation> EvaluateAsync(string project, CancellationToken cancellationToken);
}

/// <summary>Asks MSBuild, so that conditions, imports and patterns mean the same as in a build. Nothing is compiled.</summary>
/// <param name="environment">What to change in the environment of MSBuild.</param>
internal sealed class MSBuildEvaluator(IReadOnlyDictionary<string, string>? environment = null) : IProjectEvaluator, IDisposable
{
    // Each one is a process.
    private static readonly string[] SharedFiles = ["Directory.Packages.props", "Directory.Build.props", "Directory.Build.targets", "NuGet.config", "nuget.config"];

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _restored = new(FilePath.Comparer);
    private readonly SemaphoreSlim _places = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 4));

    public async Task<Evaluation> EvaluateAsync(string project, CancellationToken cancellationToken)
    {
        await _places.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The references to NuGet packages are only there after a restore, which takes longer.
            var isRestored = IsRestored(project);
            var start = DateTime.UtcNow;
            var result = await RunAsync(project, withRestore: !isRestored, cancellationToken).ConfigureAwait(false);
            _restored[project] = isRestored ? _restored.GetValueOrDefault(project) : start;
            return result.ManifestPath is null && isRestored ? await RunAsync(project, withRestore: true, cancellationToken).ConfigureAwait(false) : result;
        }
        finally
        {
            _places.Release();
        }
    }

    public void Dispose() => _places.Dispose();

    /// <summary>Whether NuGet looked at the project after its last change.</summary>
    private bool IsRestored(string project)
    {
        var folder = Path.GetDirectoryName(project)!;
        var assets = new FileInfo(Path.Combine(folder, "obj", "project.assets.json"));
        if (!assets.Exists)
        {
            return false;
        }

        // NuGet does not write this file again when nothing changed for it.
        var last = _restored.GetValueOrDefault(project) is var ours && ours > assets.LastWriteTimeUtc ? ours : assets.LastWriteTimeUtc;
        var files = new List<string> { project };
        for (var parent = folder; parent is not null; parent = Path.GetDirectoryName(parent))
        {
            files.AddRange(SharedFiles.Select(name => Path.Combine(parent, name)));
        }

        return files.TrueForAll(path => !File.Exists(path) || File.GetLastWriteTimeUtc(path) <= last);
    }

    private async Task<Evaluation> RunAsync(string project, bool withRestore, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(project)!;
        var start = new ProcessStartInfo(
            Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            [
                "msbuild", project, "-nologo", "-t:PgdtWriteBuildManifest", "-getProperty:PgdtBuildManifest", "-p:DesignTimeBuild=true", "-p:BuildProjectReferences=false",
                .. withRestore ? ["-restore"] : Array.Empty<string>(),
            ])
        {
            WorkingDirectory = directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        // Those of Visual Studio would choose another MSBuild and another SDK.
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            start.Environment.Remove(name);
        }

        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        // Node reuse leaves processes behind, that hold the files of the SDK.
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            return new(null, LanguageServerMessages.ProjectNoSdk());
        }

        try
        {
            process.StandardInput.Close();
            var (output, errors) = (process.StandardOutput.ReadToEndAsync(cancellationToken), process.StandardError.ReadToEndAsync(cancellationToken));
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var lines = Lines(await output.ConfigureAwait(false));
            if (process.ExitCode == 0 && lines is [.., var last] && Path.GetFullPath(last, directory) is var manifest && File.Exists(manifest))
            {
                return new(manifest);
            }

            // MSBuild writes its errors on either of the two.
            string[] all = [.. Lines(await errors.ConfigureAwait(false)), .. lines];
            return new(null, LanguageServerMessages.ProjectBuildTool(Array.Find(all, line => line.Contains(": error ", StringComparison.Ordinal)) ?? all.FirstOrDefault() ?? $"dotnet msbuild: {process.ExitCode}"));
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
