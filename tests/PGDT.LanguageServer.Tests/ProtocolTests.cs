using StreamJsonRpc;

namespace PGDT.LanguageServer.Tests;

/// <summary>What PGDT adds to the protocol, and how the server behaves.</summary>
[UnitTest]
public class ProtocolTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_server_says_what_it_can_do()
    {
        await using var workspace = new TestWorkspace();
        var client = await workspace.ConnectAsync();

        client.Capabilities!["serverInfo"]!["version"]!.ToString().Should().NotBeEmpty();
        Snapshot.Json(TestClient.IndentAll(client.Capabilities["capabilities"]!));
    }

    [Fact]
    public async Task The_model_of_a_project_is_a_tree_with_its_references()
    {
        await using var workspace = new TestWorkspace().Project("shell/shell.pgproj").File("shell/users.sql", "CREATE TABLE users (id int);")
            .Project("plugin/plugin.pgproj", "shell/bin/shell.pgpac", "extension:citext").File("plugin/all.sql", """
                CREATE EXTENSION citext;
                CREATE SCHEMA empty;
                CREATE SCHEMA app;
                CREATE TABLE app.t (id int CONSTRAINT t_key PRIMARY KEY, name citext);
                CREATE FUNCTION app.f(int) RETURNS int LANGUAGE sql AS 'SELECT 1';
                CREATE VIEW v AS SELECT id FROM users;
                """);
        var client = await workspace.ConnectAsync();
        client.Diagnostics.Should().BeEmpty();

        Snapshot.Json(client.Indent((await client.CallAsync("pgdt/projectModel", new { project = workspace.Uri("plugin/plugin.pgproj") }))!));
        Snapshot.Json(client.Indent((await client.CallAsync("pgdt/projects"))!), "projects");
        client.Notifications.Should().Contain("""pgdt/projectChanged {"uri":"plugin/plugin.pgproj","name":"plugin","state":{"id":"ready","label":"Ready"}}""");
    }

    [Fact]
    public async Task An_element_has_a_script()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("t.sql", "CREATE TABLE t (id int CONSTRAINT t_key PRIMARY KEY); COMMENT ON TABLE t IS 'x';");
        var client = await workspace.ConnectAsync();

        Snapshot.Sql((await ScriptAsync("table:public.t"))!);
        (await ScriptAsync("table:public.other")).Should().BeNull();
        (await ScriptAsync("nonsense")).Should().BeNull();

        async Task<string?> ScriptAsync(string element) => (string?)(await client.CallAsync("pgdt/elementScript", new { project = workspace.Uri("p.pgproj"), element }))?["script"];
    }

    [Fact]
    public async Task The_state_of_the_build_is_known()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("t.sql", "CREATE TABLE t (id int);");
        var client = await workspace.ConnectAsync();
        (await StatusAsync()).Should().Be("0 errors, output , current false");

        workspace.File("obj/p.pgpac", "");
        File.SetLastWriteTimeUtc(workspace["obj/p.pgpac"], DateTime.UtcNow.AddMinutes(1));
        (await StatusAsync()).Should().Be("0 errors, output p.pgpac, current true");

        await client.OpenAsync("t.sql", "CREATE TABLE t (id int);");
        (await StatusAsync()).Should().EndWith("current true");
        await client.ReplaceAsync("t.sql", "CREATE TABLE t (id nothing);");
        (await StatusAsync()).Should().Be("1 errors, output p.pgpac, current false");
        await client.CloseAsync("t.sql");

        File.SetLastWriteTimeUtc(workspace["t.sql"], DateTime.UtcNow.AddMinutes(2));
        (await StatusAsync()).Should().EndWith("current false");

        async Task<string> StatusAsync()
        {
            var status = (await client.CallAsync("pgdt/buildStatus", new { project = workspace.Uri("p.pgproj") }))!;
            ((int)status["postgresVersion"]!).Should().BeGreaterThan(14);
            return $"{status["errors"]} errors, output {Path.GetFileName((string?)status["output"])}, current {status["isOutputCurrent"]!.ToJsonString()}";
        }
    }

    [Fact]
    public async Task A_question_can_be_cancelled_while_a_project_loads()
    {
        var gate = new TaskCompletionSource();
        await using var workspace = new TestWorkspace { Gate = gate.Task }.Project("p.pgproj").File("t.sql", "CREATE TABLE t (id int);");
        var connecting = workspace.ConnectAsync();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(Token);
        while (workspace.Evaluations == 0)
        {
            await Task.Delay(5, Token);
        }

        // The client of ConnectAsync waits: this is another one.
        var client = await StartAsync();
        var asked = client.CancelAsync("workspace/symbol", new { query = "t" }, source.Token);
        await client.CallAsync("pgdt/projects");
        asked.IsCompleted.Should().BeFalse();
        await source.CancelAsync();
        await FluentActions.Awaiting(() => asked).Should().ThrowAsync<OperationCanceledException>();

        gate.SetResult();
        await connecting;
        (await client.CallAsync("workspace/symbol", new { query = "t" }))!.AsArray().Should().NotBeEmpty();
        await client.DisposeAsync();

        async Task<TestClient> StartAsync()
        {
            var second = new TestClient(workspace);
            await second.CallAsync("initialize", new { workspaceFolders = Array.Empty<object>() });
            await second.NotifyAsync("initialized", new { });
            return second;
        }
    }

    [Fact]
    public async Task A_request_that_fails_does_not_stop_the_server()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("t.sql", "CREATE TABLE secret_name (id int);");
        var client = await workspace.ConnectAsync();

        await FluentActions.Awaiting(() => client.CallAsync("textDocument/hover", new { textDocument = (object?)null })).Should().ThrowAsync<RemoteRpcException>();
        await FluentActions.Awaiting(() => client.CallAsync("pgdt/projectModel", new { project = workspace.Uri("other.pgproj") })).Should().ThrowAsync<RemoteInvocationException>().Where(error => error.ErrorCode == -32803);
        await FluentActions.Awaiting(() => client.CallAsync("pgdt/unknown", new { })).Should().ThrowAsync<RemoteMethodNotFoundException>();
        await client.NotifyAsync("textDocument/didChange", new { textDocument = new { uri = workspace.Uri("t.sql") } });

        (await client.CallAsync("workspace/symbol", new { query = "secret_name" }))!.AsArray().Should().NotBeEmpty();
        client.Notifications.Should().Contain(text => text.StartsWith("window/logMessage", StringComparison.Ordinal)).And.NotContain(text => text.Contains("secret_name", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_life_of_a_session_follows_the_protocol()
    {
        await using var workspace = new TestWorkspace();
        await using var early = new TestClient(workspace);
        (await FluentActions.Awaiting(() => early.CallAsync("pgdt/projects")).Should().ThrowAsync<RemoteInvocationException>()).Which.ErrorCode.Should().Be(-32002);

        var client = await workspace.ConnectAsync();
        (await client.LeaveAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task The_client_is_asked_to_watch_files_when_it_can()
    {
        await using var workspace = new TestWorkspace();
        var client = await workspace.ConnectAsync(capabilities: System.Text.Json.Nodes.JsonNode.Parse("""{"workspace":{"didChangeWatchedFiles":{"dynamicRegistration":true}}}"""));

        client.Notifications.Should().ContainSingle(text => text.StartsWith("client/registerCapability", StringComparison.Ordinal)).Which.Should().Contain("**/*.sql").And.Contain("workspace/didChangeWatchedFiles");
    }

    [Theory]
    [InlineData("file:///home/a%20b/%C3%A9t%C3%A9.sql", "/home/a b/été.sql")]
    [InlineData("file:///home/a%2Bb/c%23.sql", "/home/a+b/c#.sql")]
    [InlineData("untitled:Untitled-1", null)]
    [InlineData("nonsense", null)]
    public void Paths_and_uris_are_the_same_things(string uri, string? path)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The paths of Windows have a drive");
        FilePath.FromUri(uri).Should().Be(path);
        if (path is not null)
        {
            FilePath.FromUri(FilePath.ToUri(path)).Should().Be(path);
        }
    }

    [Fact]
    public void Paths_of_Windows_are_read_as_editors_write_them()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has drives");
        FilePath.FromUri("file:///c%3A/a%20b/x.sql").Should().Be(@"c:\a b\x.sql");
        FilePath.FromUri("file:///C:/a%20b/x.sql").Should().Be(@"C:\a b\x.sql");
        FilePath.FromUri("file://server/share/x.sql").Should().Be(@"\\server\share\x.sql");
        FilePath.FromUri(FilePath.ToUri(@"C:\a b\x.sql")).Should().Be(@"C:\a b\x.sql");
        FilePath.FromUri(FilePath.ToUri(@"\\server\share\x.sql")).Should().Be(@"\\server\share\x.sql");
    }
}
