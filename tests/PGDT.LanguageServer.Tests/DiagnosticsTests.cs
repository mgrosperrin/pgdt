using System.Text.Json.Nodes;
using PGDT.Core.Messages;

namespace PGDT.LanguageServer.Tests;

/// <summary>What a client is told without asking.</summary>
[UnitTest]
public class DiagnosticsTests
{
    [Fact]
    public async Task Edits_break_and_repair_references_in_other_files()
    {
        await using var workspace = new TestWorkspace().Project("shop/shop.pgproj")
            .File("shop/users.sql", "CREATE TABLE users (id int);\n").File("shop/active.sql", "CREATE VIEW active AS\nSELECT id FROM users;\n");
        var client = await workspace.ConnectAsync();
        client.Diagnostics.Should().BeEmpty();

        await client.OpenAsync("shop/users.sql", "CREATE TABLE users (id int);\n");
        await client.EditAsync("shop/users.sql", (0, 20, 0, 22, "key"));
        await client.SettleAsync();
        client.Diagnostics.Should().Be("shop/active.sql(2,8) PGDT2036 No table of the query has the column id.");

        // Two changes in one message: the second starts from the result of the first.
        await client.EditAsync("shop/users.sql", (0, 20, 0, 23, ""), (0, 20, 0, 20, "id"));
        await client.SettleAsync();
        client.Diagnostics.Should().BeEmpty();

        await client.ReplaceAsync("shop/users.sql", "CREATE TABLE");
        await client.SettleAsync();
        client.Diagnostics.Should().Contain("shop/users.sql(1,").And.Contain("shop/active.sql(2,16) PGDT2014");

        // The disk is right again.
        await client.CloseAsync("shop/users.sql");
        await client.SettleAsync();
        client.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task A_client_can_choose_the_language_and_the_projects_in_its_options()
    {
        // Visual Studio opens the folder of the solution, and says itself which projects are in it.
        await using var workspace = new TestWorkspace()
            .Project("shop/shop.pgproj").File("shop/v.sql", "CREATE VIEW v AS SELECT * FROM missing;")
            .Project("other/other.pgproj").File("other/v.sql", "CREATE VIEW v AS SELECT * FROM missing;");
        var client = await workspace.ConnectAsync("en-US", options: new { locale = PseudoLocale.Culture.Name, folders = new[] { new { uri = FilePath.ToUri(workspace["shop"]), name = "shop" } } });

        client.Diagnostics.Should().Contain("shop/v.sql").And.NotContain("other/v.sql");
        ((string)client.RawDiagnostics("shop/v.sql").Single()!["message"]!).Should().StartWith("[");

        await client.NotifyAsync("workspace/didChangeWorkspaceFolders", new { @event = new { added = new[] { new { uri = FilePath.ToUri(workspace["other"]), name = "other" } }, removed = Array.Empty<object>() } });
        await client.SettleAsync();
        client.Diagnostics.Should().Contain("other/v.sql");
    }

    [Fact]
    public async Task A_client_can_give_projects_in_place_of_folders()
    {
        await using var workspace = new TestWorkspace()
            .Project("shop/shop.pgproj").File("shop/v.sql", "CREATE VIEW v AS SELECT * FROM missing;")
            .Project("shop/inside/inside.pgproj").File("shop/inside/w.sql", "CREATE VIEW w AS SELECT * FROM missing;");
        object[] shop = [new { uri = FilePath.ToUri(workspace["shop/shop.pgproj"]), name = "shop" }], inside = [new { uri = FilePath.ToUri(workspace["shop/inside/inside.pgproj"]), name = "inside" }];
        var client = await workspace.ConnectAsync("en-US", options: new { folders = shop });
        (await Projects()).Should().Equal("shop");

        await client.NotifyAsync("workspace/didChangeWorkspaceFolders", new { @event = new { added = inside, removed = shop } });
        await client.SettleAsync();

        (await Projects()).Should().Equal("inside");

        async Task<IEnumerable<string>> Projects() => (await client.CallAsync("pgdt/projects"))!["projects"]!.AsArray().Select(project => (string)project!["name"]!);
    }

    [Fact]
    public async Task A_diagnostic_has_its_code_its_page_and_the_same_id_in_all_languages()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("v.sql", "CREATE VIEW v AS SELECT * FROM missing;");
        var english = await workspace.ConnectAsync("en-US");
        var other = await workspace.ConnectAsync(PseudoLocale.Culture.Name);
        await english.SettleAsync();
        await other.SettleAsync();

        var (first, second) = (english.RawDiagnostics("v.sql").Single()!, other.RawDiagnostics("v.sql").Single()!);
        Snapshot.Json(TestClient.IndentAll(first));
        ((string)second["message"]!).Should().StartWith("[").And.Contain("missing").And.NotBe((string)first["message"]!);
        second["data"]!["messageId"]!.ToString().Should().Be(first["data"]!["messageId"]!.ToString());

        // A change that one makes is there for both, and MSBuild ran once.
        await english.OpenAsync("v.sql", "CREATE VIEW v AS SELECT 1 AS x;");
        await english.SettleAsync();
        await other.SettleAsync();
        (english.Diagnostics + other.Diagnostics).Should().BeEmpty();
        workspace.Evaluations.Should().Be(1);
    }

    [Fact]
    public async Task Files_come_and_go_on_the_disk()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("v.sql", "CREATE VIEW v AS SELECT x FROM t;");
        var client = await workspace.ConnectAsync();
        client.Diagnostics.Should().Contain("PGDT2014");

        workspace.File("t.sql", "CREATE TABLE t (x int);");
        await client.FilesChangedAsync(("t.sql", 1));
        await client.SettleAsync();
        client.Diagnostics.Should().BeEmpty();

        workspace.File("t.sql", "CREATE TABLE t (y int);");
        await client.FilesChangedAsync(("t.sql", 2));
        await client.SettleAsync();
        client.Diagnostics.Should().Contain("v.sql(1,25) PGDT2036");
        workspace.Evaluations.Should().Be(2, "the project has the same files");

        File.Delete(workspace["v.sql"]);
        await client.FilesChangedAsync(("v.sql", 3));
        await client.SettleAsync();
        client.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task Files_of_no_project_are_ignored()
    {
        await using var workspace = new TestWorkspace().Project("p/p.pgproj").File("other/x.sql", "nonsense");
        var client = await workspace.ConnectAsync();

        await client.OpenAsync("other/x.sql", "more nonsense");
        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri = "untitled:1", languageId = "sql", version = 1, text = "nonsense" } });
        await client.SettleAsync();

        client.Diagnostics.Should().BeEmpty();
        (await client.AskAsync("textDocument/documentSymbol", "other/x.sql", "non"))!.AsArray().Should().BeEmpty();
        (await client.AskAsync("textDocument/hover", "other/x.sql", "non")).Should().BeNull();
    }

    [Fact]
    public async Task A_project_that_MSBuild_refuses_says_why_and_works_when_it_is_repaired()
    {
        await using var workspace = new TestWorkspace().Broken("p.pgproj").File("v.sql", "CREATE VIEW v AS SELECT 1 AS x;");
        var client = await workspace.ConnectAsync();
        client.Diagnostics.Should().StartWith("p.pgproj(1,1) PGDT0030").And.Contain("MSB4025");
        (await client.CallAsync("pgdt/projects"))!["projects"]![0]!["state"]!["id"]!.ToString().Should().Be("failed");

        workspace.Project("p.pgproj");
        await client.FilesChangedAsync(("p.pgproj", 2));
        await client.SettleAsync();
        client.Diagnostics.Should().BeEmpty();
        (await client.AskAsync("textDocument/documentSymbol", "v.sql", "CREATE"))!.AsArray().Should().ContainSingle();

        File.Delete(workspace["p.pgproj"]);
        await client.FilesChangedAsync(("p.pgproj", 3));
        await client.SettleAsync();
        (await client.CallAsync("pgdt/projects"))!["projects"]!.AsArray().Should().BeEmpty();
        client.Notifications.Should().Contain(text => text.StartsWith("pgdt/projectRemoved", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_change_in_a_project_shows_in_those_that_use_it()
    {
        await using var workspace = new TestWorkspace().Project("shell/shell.pgproj").File("shell/users.sql", "CREATE TABLE users (id int);")
            .Project("plugin/plugin.pgproj", "shell/bin/shell.pgpac").File("plugin/v.sql", "CREATE VIEW v AS SELECT id FROM users;")
            .Project("app/app.pgproj", "plugin/bin/plugin.pgpac:merge", "shell/bin/shell.pgpac:merge");
        var client = await workspace.ConnectAsync();
        client.Diagnostics.Should().BeEmpty();

        // Nothing was built, and nothing is saved.
        await client.OpenAsync("shell/users.sql", "CREATE TABLE users (key int);");
        await client.SettleAsync();
        client.Diagnostics.Should().Contain("plugin/v.sql(1,25) PGDT2036");

        await client.ReplaceAsync("shell/users.sql", "CREATE TABLE users (id int);");
        await client.SettleAsync();
        client.Diagnostics.Should().BeEmpty();
        workspace.Evaluations.Should().Be(3);
    }

    [Fact]
    public async Task Projects_that_use_each_other_do_not_wait_for_ever()
    {
        await using var workspace = new TestWorkspace().Project("a/a.pgproj", "b/bin/b.pgpac").Project("b/b.pgproj", "c/bin/c.pgpac").Project("c/c.pgproj", "a/bin/a.pgpac").File("a/x.sql", "CREATE SCHEMA x;");
        var client = await workspace.ConnectAsync();

        client.Diagnostics.Should().Contain("PGDT");
        (await client.AskAsync("textDocument/documentSymbol", "a/x.sql", "x"))!.AsArray().Should().ContainSingle();
    }

    [Fact]
    public async Task A_burst_of_changes_is_computed_once()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("t.sql", "");
        var client = await workspace.ConnectAsync();
        await client.OpenAsync("t.sql", "");
        await client.SettleAsync();
        var count = 0;
        workspace.Server.Compiled += _ => Interlocked.Increment(ref count);

        const string Text = "CREATE TABLE t (x int);";
        for (var index = 0; index < Text.Length; index++)
        {
            await client.EditAsync("t.sql", (0, index, 0, index, Text[index].ToString()));
        }

        await client.SettleAsync();
        client.Diagnostics.Should().BeEmpty();
        count.Should().BeInRange(1, 10);
        (await client.CallAsync("workspace/symbol", new { query = "t" }))!.AsArray().Should().NotBeEmpty();
    }

    [Fact]
    public async Task Folders_of_the_workspace_can_change()
    {
        await using var workspace = new TestWorkspace().Project("a/a.pgproj").File("a/x.sql", "bad").Project("b/b.pgproj");
        var client = await workspace.ConnectAsync();
        client.Diagnostics.Should().Contain("a/x.sql");

        await ChangeAsync(new JsonArray(), new JsonArray(new JsonObject { ["uri"] = workspace.Uri("a") }));
        client.Diagnostics.Should().BeEmpty();
        (await client.CallAsync("pgdt/projects"))!["projects"]!.AsArray().Should().ContainSingle();

        await ChangeAsync(new JsonArray(new JsonObject { ["uri"] = workspace.Uri("a") }), new JsonArray());
        client.Diagnostics.Should().Contain("a/x.sql");

        async Task ChangeAsync(JsonArray added, JsonArray removed)
        {
            await client.NotifyAsync("workspace/didChangeWorkspaceFolders", new { @event = new { added, removed } });
            await client.SettleAsync();
        }
    }
}
