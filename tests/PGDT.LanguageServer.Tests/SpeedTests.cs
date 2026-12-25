using System.Diagnostics;

namespace PGDT.LanguageServer.Tests;

/// <summary>
/// The time that a user waits. The targets are 10 s to load the project, 300 ms from a key to the Diagnostics and 1 s to
/// start: the limits here are higher, because tests share the processor with others.
/// </summary>
[UnitTest]
public class SpeedTests
{
    private const int Files = 2_000;

    [Fact]
    public async Task A_large_project_opens_and_stays_fast_to_edit()
    {
        await using var workspace = new TestWorkspace(TimeSpan.FromMilliseconds(50)).Project("large.pgproj");
        for (var number = 0; number < Files; number++)
        {
            // With the columns and the keys, 10,000 elements and more.
            workspace.File($"{number}.sql", number % 4 == 3
                ? $"CREATE VIEW v{number} AS SELECT t.id, t.name, t.next FROM t{number - 1} AS t WHERE t.id > 0;"
                : $"CREATE TABLE t{number} (id int CONSTRAINT k{number} PRIMARY KEY, name text NOT NULL, next int CONSTRAINT f{number} REFERENCES t{Math.Max(number - (number % 4), 0)} (id));");
        }

        var watch = Stopwatch.StartNew();
        var client = await workspace.ConnectAsync();
        var load = watch.ElapsedMilliseconds;
        client.Diagnostics.Should().BeEmpty();

        const string Text = "CREATE TABLE t1000 (id int CONSTRAINT k1000 PRIMARY KEY, name text NOT NULL, next int);";
        await client.OpenAsync("1000.sql", Text);
        await client.SettleAsync();
        var edits = new List<long>();
        for (var attempt = 0; attempt < 10; attempt++)
        {
            // Each one breaks or repairs the keys of other files.
            var expected = attempt % 2 == 0;
            watch.Restart();
            await client.EditAsync("1000.sql", expected ? (0, 20, 0, 22, "ix") : (0, 20, 0, 22, "id"));
            while (client.Diagnostics.Length > 0 != expected)
            {
                await Task.Delay(1, TestContext.Current.CancellationToken);
            }

            edits.Add(watch.ElapsedMilliseconds);
            await client.SettleAsync();
        }

        watch.Restart();
        (await client.PlacesAsync("textDocument/references", "1000.sql", "t|1000")).Should().Be("1000.sql(1,14) 1001.sql(1,115) 1002.sql(1,115)");
        var references = watch.ElapsedMilliseconds;
        // Proposals come while the user writes, and do not wait for the compiler.
        var completions = new List<long>();
        foreach (var text in new[] { "SELECT t100| FROM t1000", "SELECT * FROM |", "SELECT x.| FROM t1000 AS x", "SELECT * FROM t1000 AS x WHERE |", "CREATE TABLE z (id b|" })
        {
            await client.AskWhileWritingAsync("textDocument/completion", "1000.sql", text);
            watch.Restart();
            (await client.AskWhileWritingAsync("textDocument/completion", "1000.sql", text))!["items"]!.AsArray().Should().NotBeEmpty(text);
            completions.Add(watch.ElapsedMilliseconds);
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"load {load} ms; edits {string.Join(", ", edits)} ms; references {references} ms; completions {string.Join(", ", completions)} ms");
        completions.Min().Should().BeLessThan(500);

        // Measured once only: all the tests of the solution can run at the same time.
        load.Should().BeLessThan(120_000);
        edits.Min().Should().BeLessThan(1_000);
        references.Should().BeLessThan(5_000);
    }

    [Fact]
    public async Task An_empty_workspace_starts_at_once()
    {
        // The program itself, as an editor starts it.
        await using var workspace = new TestWorkspace();
        var times = new List<long>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var watch = Stopwatch.StartNew();
            using var process = Process.Start(new ProcessStartInfo(
                Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", [typeof(Session).Assembly.Location, "--log-file", workspace["program.log"]])
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            using var rpc = new StreamJsonRpc.JsonRpc(new StreamJsonRpc.HeaderDelimitedMessageHandler(process.StandardInput.BaseStream, process.StandardOutput.BaseStream, new StreamJsonRpc.SystemTextJsonFormatter()));
            rpc.StartListening();
            var token = TestContext.Current.CancellationToken;
            await rpc.InvokeWithParameterObjectAsync<System.Text.Json.Nodes.JsonNode>("initialize", new { workspaceFolders = new[] { new { uri = FilePath.ToUri(workspace.Directory) } } }, token);
            times.Add(watch.ElapsedMilliseconds);
            await rpc.NotifyWithParameterObjectAsync("initialized", new { });
            await rpc.InvokeWithParameterObjectAsync<object?>("shutdown", null, token);
            await rpc.NotifyAsync("exit");
            await process.WaitForExitAsync(token);
            process.ExitCode.Should().Be(0);
            (await process.StandardError.ReadToEndAsync(token)).Should().BeEmpty();
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"start {string.Join(", ", times)} ms");
        times.Min().Should().BeLessThan(5_000);
    }
}
