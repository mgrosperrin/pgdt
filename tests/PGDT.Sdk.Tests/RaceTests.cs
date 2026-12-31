#pragma warning disable CA1861
using System.Collections.Concurrent;
using PGDT.LanguageServer;

namespace PGDT.Sdk.Tests;

public sealed class RaceTests(SdkFixture sdk)
{
    [Fact]
    public async Task Race()
    {
        var token = TestContext.Current.CancellationToken;
        var said = new ConcurrentBag<string>();
        var count = 0;
        var end = DateTime.UtcNow.AddMinutes(6);
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            while (DateTime.UtcNow < end)
            {
                var workspace = new Workspace(sdk)
                    .Project("shell/Shell.pgproj").File("shell/users.sql", "CREATE TABLE users (id int);")
                    .Project("plugin/Plugin.pgproj", "", "<ProjectReference Include=\"../shell/Shell.pgproj\" />").File("plugin/v.sql", "CREATE VIEW v AS SELECT id FROM users;");
                using var evaluator = new MSBuildEvaluator(new Dictionary<string, string> { ["NUGET_PACKAGES"] = sdk.PackagesFolder, ["DOTNET_CLI_UI_LANGUAGE"] = "en" });
                var results = await Task.WhenAll(new[] { "shell/Shell.pgproj", "plugin/Plugin.pgproj" }.Select(project => Task.Run(() => evaluator.EvaluateAsync(workspace[project], token), token)));
                Interlocked.Increment(ref count);
                foreach (var result in results.Where(result => result.ManifestPath is null))
                {
                    said.Add(result.Problem!.ToString());
                }
            }
        }, token)));
        Assert.Fail($"RESULT: {said.Count} failed of {count}: {string.Join(" ### ", said.Take(6))}");
    }
}
