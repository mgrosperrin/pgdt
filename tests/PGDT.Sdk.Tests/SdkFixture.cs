using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using PGDT.Package;
using PGDT.Sdk.Tests;

[assembly: AssemblyFixture(typeof(SdkFixture))]

namespace PGDT.Sdk.Tests;

/// <summary>
/// The SDK as a user gets it: from a NuGet feed, extracted once in a folder of its own, so that nothing comes from the
/// cache of the machine.
/// </summary>
public sealed class SdkFixture : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pgdt sdk ").FullName;
    private int _count;

    public SdkFixture()
    {
        var feed = Path.Combine(RepositoryRoot(), "artifacts", "local-feed");
        Version = Path.GetFileNameWithoutExtension(Latest("PGDT.Sdk.*.nupkg"))["PGDT.Sdk.".Length..];
        TemplatePackage = Latest("PGDT.Templates.*.nupkg");
        File.WriteAllText(Path.Combine(_root, "nuget.config"), $"""
            <configuration>
              <packageSources><clear /><add key="local-feed" value="{feed}" /></packageSources>
            </configuration>
            """);

        string Latest(string pattern) => Directory.GetFiles(feed, pattern).MaxBy(File.GetLastWriteTimeUtc)!;
    }

    /// <summary>The path of the package of templates.</summary>
    public string TemplatePackage { get; }

    /// <summary>The version of the SDK in the feed.</summary>
    public string Version { get; }

    /// <summary>Where NuGet extracts packages.</summary>
    public string PackagesFolder => Path.Combine(_root, "packages");

    /// <summary>An empty folder for a test.</summary>
    public string CreateDirectory() => Directory.CreateDirectory(Path.Combine(_root, $"été {Interlocked.Increment(ref _count)}")).FullName;

    /// <summary>Runs the program <c>dotnet</c>, or another one.</summary>
    public async Task<(int ExitCode, string Output)> RunAsync(string directory, string[] arguments, string program = "dotnet")
    {
        var start = new ProcessStartInfo(program, arguments)
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        // Those of the test run would choose its SDK and its MSBuild.
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            start.Environment.Remove(name);
        }

        start.Environment.Remove("DOTNET_HOST_PATH");
        start.Environment["NUGET_PACKAGES"] = PackagesFolder;
        // The templates that dotnet new installs go there, not in those of the user.
        start.Environment["DOTNET_CLI_HOME"] = Path.Combine(_root, "home");
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";

        // A process that stays would keep the files of the SDK open, or an old version of them.
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";

        var token = TestContext.Current.CancellationToken;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        return (process.ExitCode, await output + await error);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    internal static string RepositoryRoot([CallerFilePath] string path = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));
}

/// <summary>A folder with the files of one or more database projects.</summary>
internal sealed class Workspace(SdkFixture sdk)
{
    public string Directory { get; } = sdk.CreateDirectory();

    public string this[string path] => Path.Combine(Directory, path);

    /// <summary>Writes a project file.</summary>
    public Workspace Project(string path, string properties = "", string items = "") => File(path, $"""
        <Project Sdk="PGDT.Sdk/{sdk.Version}">
          <PropertyGroup>{properties}</PropertyGroup>
          <ItemGroup>{items}</ItemGroup>
        </Project>
        """);

    public Workspace File(string path, string text)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(this[path])!);
        System.IO.File.WriteAllText(this[path], text);
        return this;
    }

    public async Task<string> BuildAsync(string project, params string[] arguments)
    {
        var (exitCode, output) = await TryBuildAsync(project, arguments);
        exitCode.Should().Be(0, output);
        return output;
    }

    public Task<(int ExitCode, string Output)> TryBuildAsync(string project, params string[] arguments) =>
        sdk.RunAsync(Directory, ["build", project, "--nologo", .. arguments]);

    public PackageReader Package(string path) => PackageReader.Open(new MemoryStream(System.IO.File.ReadAllBytes(this[path])));
}
