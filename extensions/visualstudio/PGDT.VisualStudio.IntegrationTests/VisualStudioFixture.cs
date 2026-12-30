using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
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
        _process = Process.Start(Path.Combine(InstallationPath(), "Common7", "IDE", "devenv.exe"), Experimental + " /nosplash");
    }

    /// <summary>A temporary folder for the solutions.</summary>
    public string Folder { get; }

    /// <summary>Does something in Visual Studio, which wants a thread of its kind (STA).</summary>
    public void Run(Action<DTE2> act)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                MessageFilter.Register();
                act(Wait.For(() => Find((uint)_process.Id), "Visual Studio is ready: does it show a dialog?", TimeSpan.FromSeconds(90)));
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromMinutes(3)))
        {
            _stuck = true;
            throw new TimeoutException("Visual Studio does not answer. It probably shows a dialog that waits for a person.");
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
            if (!_stuck)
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
            if (!_process.WaitForExit(_stuck ? 0 : 20_000))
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

    private static string InstallationPath()
    {
        var start = new ProcessStartInfo(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe"),
            "-version [18.0,19.0) -latest -property installationPath")
        { RedirectStandardOutput = true, UseShellExecute = false };
        using var search = Process.Start(start);
        return search.StandardOutput.ReadToEnd().Trim() is { Length: > 0 } path ? path : throw new InvalidOperationException("Visual Studio 2026 is needed.");
    }

    private static string RepositoryRoot()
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

    private static DTE2? Find(uint id)
    {
        Marshal.ThrowExceptionForHR(GetRunningObjectTable(0, out var table));
        table.EnumRunning(out var names);
        var name = new IMoniker[1];
        while (names.Next(1, name, IntPtr.Zero) == 0)
        {
            Marshal.ThrowExceptionForHR(CreateBindCtx(0, out var context));
            name[0].GetDisplayName(context, null, out var display);
            if (display == "!VisualStudio.DTE.18.0:" + id)
            {
                table.GetObject(name[0], out var dte);
                return (DTE2)dte;
            }
        }

        return null;
    }

    [DllImport("ole32.dll")]
    private static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable table);

    [DllImport("ole32.dll")]
    private static extern int CreateBindCtx(int reserved, out IBindCtx context);
}
