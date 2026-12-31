using System.Collections.Concurrent;
using System.Diagnostics;
using System.Management;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;
using EnvDTE80;

[assembly: AssemblyFixture(typeof(PGDT.VisualStudio.IntegrationTests.VisualStudioFixture))]
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace PGDT.VisualStudio.IntegrationTests;

/// <summary>
/// The experimental instance of Visual Studio, that deploy.ps1 gave the extension to. The normal instance is never touched.
/// </summary>
public sealed class VisualStudioFixture : IDisposable
{
    private const string Experimental = "/rootsuffix Exp";
    private readonly Process _process;
    private bool _stuck;
    private TimeoutException? _notReady;
    private bool _isQuiet;

    public VisualStudioFixture()
    {
        if (Running() is not 0)
        {
            throw new InvalidOperationException("Close the experimental instance of Visual Studio first.");
        }

        Folder = Path.Combine(Path.GetTempPath(), "pgdt-vs", Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(Folder);
        // Projects take PGDT.Sdk from here: build it with 'eng/build.ps1 local-feed'.
        File.WriteAllText(Path.Combine(Folder, "nuget.config"), $"""
            <configuration>
              <packageSources>
                <clear />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                <add key="local-feed" value="{Path.Combine(RepositoryRoot(), "artifacts", "local-feed")}" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="nuget.org"><package pattern="*" /></packageSource>
                <packageSource key="local-feed"><package pattern="PGDT.*" /></packageSource>
              </packageSourceMapping>
            </configuration>
            """);
        // With a solution, Visual Studio does not show the start window, which would be in front of all the others.
        var solution = Path.Combine(Folder, "empty.slnx");
        File.WriteAllText(solution, "<Solution />");
        _process = Process.Start(Path.Combine(InstallationPath(), "Common7", "IDE", "devenv.exe"), $"\"{solution}\" {Experimental} /nosplash /log \"{ActivityLog}\"");
    }

    /// <summary>The window of Visual Studio. It does not say it itself while it shows a dialog.</summary>
    internal static IntPtr MainWindow { get; private set; }

    /// <summary>What went wrong beside a test, in a thread of its own.</summary>
    internal static ConcurrentQueue<string> Notes { get; } = new();

    /// <summary>A temporary folder for the solutions.</summary>
    public string Folder { get; }

    private string ActivityLog => Path.Combine(Folder, "activity.xml");

    /// <summary>Does something in Visual Studio, which wants a thread of its kind (STA).</summary>
    public void Run(Action<DTE2> act, [CallerMemberName] string name = "")
    {
        if (_stuck)
        {
            throw new InvalidOperationException("Visual Studio does not answer since another test.");
        }

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            DTE2? dte = null;
            try
            {
                MessageFilter.Register();
                dte = Start();
                if (!_isQuiet)
                {
                    CloseNews(dte);
                    MainWindow = dte.MainWindow.HWnd;
                }

                Wait.Until(
                    () =>
                    {
                        // Another window can close while this reads it.
                        Screen.CloseStartWindow((uint)_process.Id);
                        return true;
                    },
                    "the start window is closed");
                act(dte);
            }
            catch (Exception e)
            {
                Screen.Save("failed-" + name);
                failure = e;
                if (dte is not null)
                {
                    string[] seen = [e.Message, .. Notes.Select(note => "--- Beside: " + note), "--- Screen: " + string.Join(" | ", Screen.Texts())];
                    failure = new InvalidOperationException(string.Join(Environment.NewLine, seen), e);
                    // Behind a dialog, Visual Studio does not answer.
                    Screen.CloseDialogs(_process.Id);
                    try
                    {
                        failure = new InvalidOperationException(string.Join(Environment.NewLine, seen.Concat(WhatItSays(dte))), e);
                    }
                    catch (Exception) when (_stuck)
                    {
                        // Nobody waits for this any more, and Visual Studio is gone.
                    }
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromMinutes(5)))
        {
            _stuck = true;
            Screen.Save("stuck-" + name);
            throw new TimeoutException("Visual Studio does not answer. It probably shows a dialog that waits for a person: " + string.Join(" | ", Screen.Texts()) + Environment.NewLine + Stacks(), failure);
        }

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    public void Dispose()
    {
        try
        {
            if (!_stuck && _notReady is null)
            {
                Run(dte =>
                {
                    dte.Solution.Close(false);
                    dte.Quit();
                });
            }
        }
        finally
        {
            if (!_process.WaitForExit(_stuck || _notReady is not null ? 0 : 20_000))
            {
                _process.Kill();
            }
        }

        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (IOException)
        {
            // MSBuild keeps some files for a moment. The folder is temporary.
        }
    }

    /// <summary>Waits until Visual Studio is ready. When it never is, the first test says why and the others do not wait.</summary>
    private DTE2 Start()
    {
        if (_notReady is not null)
        {
            throw new InvalidOperationException("Visual Studio did not start: see the first test that failed.", _notReady);
        }

        try
        {
            return Wait.For(() => Find((uint)_process.Id), "Visual Studio is ready", TimeSpan.FromMinutes(2));
        }
        catch (TimeoutException exception)
        {
            var state = _process.HasExited ? $"it ended with the code {_process.ExitCode}" : "it runs";
            _notReady = new TimeoutException($"{exception.Message}: {state}. Its windows: {string.Join(" | ", Screen.Texts())}. The instances that answer: {string.Join(", ", Instances())}", exception);
            throw _notReady;
        }
    }

    /// <summary>What Visual Studio waits for. A program for this processor reads it: this one is always for x64.</summary>
    private string Stacks()
    {
        // Outside of the repository, which has its own versions of packages.
        var program = Path.Combine(Folder, "stacks.cs");
        File.Copy(Path.Combine(RepositoryRoot(), "extensions", "visualstudio", "stacks.cs"), program, overwrite: true);
        using var stacks = Process.Start(new ProcessStartInfo("dotnet", $"run \"{program}\" -- {_process.Id}") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Folder });
        var (output, error) = (stacks.StandardOutput.ReadToEndAsync(), stacks.StandardError.ReadToEndAsync());
        if (!stacks.WaitForExit(120_000))
        {
            stacks.Kill();
        }

        return output.Result + error.Result;
    }

    /// <summary>A new version of Visual Studio shows its news a moment after its start, in front of what the test opens.</summary>
    private void CloseNews(DTE2 dte)
    {
        _isQuiet = true;
        try
        {
            Wait.For(() => dte.Windows.Cast<EnvDTE.Window>().FirstOrDefault(window => window.Caption == "What's new"), "the news").Close();
        }
        catch (TimeoutException)
        {
            // It has none.
        }
    }

    /// <summary>The entries of the log of Visual Studio.</summary>
    public IEnumerable<string> Logged()
    {
        // Visual Studio still writes it.
        using var log = new StreamReader(new FileStream(ActivityLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return Regex.Matches(log.ReadToEnd(), "<entry>.*?</entry>", RegexOptions.Singleline).Cast<Match>().Select(entry => entry.Value);
    }

    /// <summary>The errors that the editor shows to a person, in a bar at the top.</summary>
    /// <param name="before">How many entries the log had before the test: the other tests use the same instance.</param>
    public List<string> EditorErrors(int before) => [.. Logged().Skip(before).Where(entry => entry.Contains("<type>Error") && entry.Contains("Editor Extension")).Select(entry => entry.Length > 1500 ? entry.Substring(0, 1500) : entry)];

    /// <summary>What a person would look at when something does not work: the Output window, and the errors of the log.</summary>
    private List<string> WhatItSays(DTE2 dte)
    {
        var said = new List<string>();
        foreach (EnvDTE.OutputWindowPane pane in dte.ToolWindows.OutputWindow.OutputWindowPanes)
        {
            try
            {
                var text = pane.TextDocument.StartPoint.CreateEditPoint().GetText(pane.TextDocument.EndPoint).Trim();
                if (text != "")
                {
                    said.Add($"--- Output, {pane.Name}: {(text.Length > 1500 ? "..." + text.Substring(text.Length - 1500) : text)}");
                }
            }
            catch (COMException)
            {
                // One that Visual Studio never showed.
            }
        }

        try
        {
            said.AddRange(Logged()
                .Where(entry => !entry.Contains("LocalFileSystemProvider") && entry.Contains("<type>Error") || (entry.Contains("<type>Warning") && entry.Contains("PGDT")))
                .Select(entry => Regex.Replace(Regex.Replace(entry, "<record>.*?</record>|<[^>]+>", " "), "\\s+", " ")).Distinct()
                .Select(entry => "--- Log: " + (entry.Length > 900 ? entry.Substring(0, 900) : entry)).Reverse().Take(12));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            said.Add("--- The log cannot be read: " + exception.Message);
        }

        return said;
    }

    private static List<string> Instances() => [.. RunningObjects().Select(item => item.Name).Where(name => name.StartsWith("!VisualStudio.DTE", StringComparison.Ordinal))];

    private static string InstallationPath()
    {
        var start = new ProcessStartInfo(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe"),
            "-version [18.0,19.0) -latest -property installationPath")
        { RedirectStandardOutput = true, UseShellExecute = false };
        using var search = Process.Start(start);
        return search.StandardOutput.ReadToEnd().Trim() is { Length: > 0 } path ? path : throw new InvalidOperationException("Visual Studio 2026 is needed.");
    }

    internal static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "PGDT.slnx")))
        {
            folder = folder.Parent;
        }

        return folder.FullName;
    }

    private static uint Running()
    {
        using var search = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'devenv.exe'");
        return search.Get().Cast<ManagementObject>()
            .Where(devenv => ((string?)devenv["CommandLine"] ?? "").IndexOf(Experimental, StringComparison.OrdinalIgnoreCase) >= 0)
            .Select(devenv => (uint)devenv["ProcessId"]).FirstOrDefault();
    }

    private static DTE2? Find(uint id) => (DTE2?)RunningObjects().FirstOrDefault(item => item.Name == "!VisualStudio.DTE.18.0:" + id).Read?.Invoke();

    private static IEnumerable<(string Name, Func<object> Read)> RunningObjects()
    {
        Marshal.ThrowExceptionForHR(GetRunningObjectTable(0, out var table));
        table.EnumRunning(out var names);
        var name = new IMoniker[1];
        while (names.Next(1, name, IntPtr.Zero) == 0)
        {
            Marshal.ThrowExceptionForHR(CreateBindCtx(0, out var context));
            name[0].GetDisplayName(context, null, out var display);
            var one = name[0];
            yield return (display, Read);

            object Read()
            {
                table.GetObject(one, out var found);
                return found;
            }
        }
    }

    [DllImport("ole32.dll")]
    private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable table);

    [DllImport("ole32.dll")]
    private static extern int CreateBindCtx(int reserved, out IBindCtx context);
}
