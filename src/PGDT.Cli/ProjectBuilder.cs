using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace PGDT.Cli;

/// <summary>How a build ended.</summary>
internal enum BuildOutcome
{
    /// <summary>The value is there.</summary>
    Success,

    /// <summary>The project has errors, which the user has seen.</summary>
    ProjectErrors,

    /// <summary>There is no .NET SDK.</summary>
    NoDotNet,
}

/// <summary>Builds a project with the .NET SDK, as the user would.</summary>
internal sealed class ProjectBuilder(Func<string, string?> environment, CultureInfo culture, TextWriter error, CancellationToken cancellationToken)
{
    /// <summary>Runs a target and gives the path that a property has then.</summary>
    /// <param name="project">The full path of the project.</param>
    /// <param name="target">What to run.</param>
    /// <param name="property">The property with the path of the result.</param>
    public async Task<(BuildOutcome Outcome, string Path)> RunAsync(string project, string target, string property)
    {
        var directory = Path.GetDirectoryName(project)!;

        // DOTNET_HOST_PATH is there when a command of the .NET SDK runs this one.
        var start = new ProcessStartInfo(
            environment("DOTNET_HOST_PATH") ?? "dotnet",
            ["build", project, "-nologo", $"-t:{target}", $"-getProperty:{property}", .. culture.Name.Length > 0 ? [$"-p:PreferredUILang={culture.Name}"] : Array.Empty<string>()])
        {
            // The place of the project decides which SDK and which package sources there are.
            WorkingDirectory = directory,
            // Ours can wait for an editor, and on Windows a program that gets such an input does not start.
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // The build runs pgdt again, with an input that is already at its end.
        start.Environment.Remove(StandardInput.CancelVariable);
        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            return (BuildOutcome.NoDotNet, "");
        }

        process.StandardInput.Close();
        try
        {
            var (output, errors) = (process.StandardOutput.ReadToEndAsync(cancellationToken), process.StandardError.ReadToEndAsync(cancellationToken));
            await process.WaitForExitAsync(cancellationToken);
            var lines = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var result = process.ExitCode == 0 && lines is [.., var last] && Path.GetFullPath(last, directory) is var path && File.Exists(path) ? path : "";

            // Errors and warnings of the project.
            foreach (var line in (await errors).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Concat(result.Length == 0 ? lines : lines[..^1]))
            {
                await error.WriteLineAsync(line);
            }

            return (result.Length == 0 ? BuildOutcome.ProjectErrors : BuildOutcome.Success, result);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }
}
