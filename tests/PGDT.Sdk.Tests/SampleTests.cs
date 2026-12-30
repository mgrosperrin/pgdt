using System.Text.RegularExpressions;

namespace PGDT.Sdk.Tests;

[BuildTest]
public sealed partial class SampleTests(SdkFixture sdk) : IClassFixture<SdkFixture>
{
    [Theory]
    [InlineData("shop", "bin/Debug/Shop.pgpac", 4)]
    [InlineData("multi-schema", "App/bin/Debug/App.pgpac", 5)]
    [InlineData("similar-documents", "bin/Debug/SimilarDocuments.pgpac", 4)]
    public async Task A_sample_builds(string name, string packagePath, int count)
    {
        var workspace = Copy(sdk, name);

        var (exitCode, output) = await sdk.RunAsync(workspace.Directory, ["build"]);

        exitCode.Should().Be(0, output);
        output.Should().Contain("0 Warning(s)").And.Contain("0 Error(s)");
        using var package = workspace.Package(packagePath);
        package.ReadModel().Elements.Count(element => element.IsDeployed).Should().Be(count);
    }

    [Fact]
    public void Getting_started_makes_the_sample()
    {
        var root = SdkFixture.RepositoryRoot();
        var page = File.ReadAllText(Path.Combine(root, "docs", "user", "getting-started.md")).ReplaceLineEndings("\n");
        var scripts = ScriptOfPage().Matches(page).ToDictionary(match => match.Groups["path"].Value, match => match.Groups["sql"].Value);

        var sample = Path.Combine(root, "samples", "shop");
        Directory.EnumerateDirectories(sample).Where(folder => Path.GetFileName(folder) is not ("bin" or "obj"))
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.sql", SearchOption.AllDirectories))
            .ToDictionary(file => Path.GetRelativePath(sample, file).Replace('\\', '/'), file => File.ReadAllText(file).ReplaceLineEndings("\n"))
            .Should().BeEquivalentTo(scripts);
    }

    /// <summary>A copy of a sample, that uses the SDK of this build.</summary>
    internal static Workspace Copy(SdkFixture sdk, string name)
    {
        var workspace = new Workspace(sdk);
        var sample = Path.Combine(SdkFixture.RepositoryRoot(), "samples", name);
        foreach (var file in Directory.EnumerateFiles(sample, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(sample, file)))
        {
            if (!file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj") && !file.EndsWith(".nupkg", StringComparison.Ordinal))
            {
                workspace.File(file, File.ReadAllText(Path.Combine(sample, file)));
            }
        }

        return workspace.File("global.json", $$"""{ "msbuild-sdks": { "PGDT.Sdk": "{{sdk.Version}}" } }""");
    }

    [GeneratedRegex("^`(?<path>[^`\n]+\\.sql)`:\n\n```sql\n(?<sql>.*?)^```$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex ScriptOfPage();
}
