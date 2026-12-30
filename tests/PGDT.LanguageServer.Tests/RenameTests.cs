using System.Text.Json.Nodes;
using PGDT.Core.Refactoring;
using StreamJsonRpc;

namespace PGDT.LanguageServer.Tests;

[UnitTest]
public class RenameTests
{
    private const string Shop = """
        CREATE SCHEMA app;
        CREATE TABLE app.orders (id int CONSTRAINT orders_pk PRIMARY KEY, total numeric);
        -- The orders of a day.
        CREATE VIEW app.day AS SELECT o.id, o.total FROM app.orders AS o;
        """;

    private static readonly JsonNode CanCreate = JsonNode.Parse("""{ "workspace": { "workspaceEdit": { "documentChanges": true, "resourceOperations": ["create"] } } }""")!;

    [Fact]
    public async Task A_rename_changes_the_scripts_and_the_refactorlog()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("a.sql", Shop).File("b.sql", "CREATE TABLE lines (order_id int CONSTRAINT lines_fk REFERENCES app.orders);\r\nCOMMENT ON TABLE app.orders IS 'x';");
        var client = await workspace.ConnectAsync(capabilities: CanCreate.DeepClone());

        ((string?)(await client.AskAsync("textDocument/prepareRename", "b.sql", "app.|orders"))!["placeholder"]).Should().Be("orders");
        await client.RenameAsync("b.sql", "app.|orders", "purchases");

        client.Diagnostics.Should().BeEmpty();
        Read(workspace, "a.sql").Should().Contain("app.purchases (").And.Contain("app.purchases AS o").And.Contain("-- The orders of a day.");
        Read(workspace, "b.sql").Should().Be("CREATE TABLE lines (order_id int CONSTRAINT lines_fk REFERENCES app.purchases);\r\nCOMMENT ON TABLE app.purchases IS 'x';");
        Log(workspace).Should().Be("table:app.orders > app.purchases");
        client.Notifications.Should().Contain(text => text.StartsWith("window/showMessage", StringComparison.Ordinal) && text.Contains("renamed app.orders", StringComparison.Ordinal))
            .And.Contain(text => text.StartsWith("pgdt/renamePlaces", StringComparison.Ordinal) && text.Contains("a.sql", StringComparison.Ordinal));

        // The second one goes to the same file, after the first.
        await client.RenameAsync("a.sql", "o.|total", "amount");
        client.Diagnostics.Should().BeEmpty();
        Read(workspace, "a.sql").Should().Contain("amount numeric").And.Contain("o.amount");
        Log(workspace).Should().StartWith("table:app.orders > app.purchases\ncolumn:app.purchases.total > app.purchases.amount");

        await client.RenameAsync("a.sql", "SCHEMA |app", "\"My shop\"");
        client.Diagnostics.Should().BeEmpty();
        Read(workspace, "b.sql").Should().Contain("REFERENCES \"My shop\".purchases");
    }

    [Theory]
    [InlineData("Purchases", "app.purchases (")]
    [InlineData(" \"Purchases\" ", "app.\"Purchases\" (")]
    [InlineData("\"a\"\"b\"", "app.\"a\"\"b\" (")]
    public async Task A_new_name_is_read_as_in_a_script(string name, string expected)
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("a.sql", Shop);
        var client = await workspace.ConnectAsync(capabilities: CanCreate.DeepClone());
        await client.RenameAsync("a.sql", "TABLE app.|orders", name);
        client.Diagnostics.Should().BeEmpty();
        Read(workspace, "a.sql").Should().Contain(expected);
    }

    [Theory]
    [InlineData("TABLE app.|orders", "my orders", "\"my orders\"")]
    [InlineData("TABLE app.|orders", "", "quotes")]
    [InlineData("TABLE app.|orders", "a.b", "quotes")]
    [InlineData("TABLE app.|orders", "day", "PGDT|day")]
    [InlineData("|SELECT", "x", "nothing to rename")]
    public async Task What_cannot_be_renamed_says_why(string place, string name, string expected)
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("a.sql", Shop);
        var client = await workspace.ConnectAsync(capabilities: CanCreate.DeepClone());
        var error = (await client.Awaiting(it => it.RenameAsync("a.sql", place, name)).Should().ThrowAsync<RemoteInvocationException>()).Which;
        error.ErrorCode.Should().Be(-32803);
        error.Message.Should().ContainAny(expected.Split('|'));
        Read(workspace, "a.sql").Should().Be(Shop);
    }

    [Fact]
    public async Task What_comes_from_elsewhere_cannot_be_renamed()
    {
        await using var workspace = new TestWorkspace().Project("user/user.pgproj", "used/obj/used.pgpac").File("user/v.sql", "CREATE VIEW v AS SELECT id, now() FROM t;")
            .Project("used/used.pgproj").File("used/t.sql", "CREATE TABLE t (id int);");
        var client = await workspace.ConnectAsync(capabilities: CanCreate.DeepClone());
        (await client.AskAsync("textDocument/prepareRename", "user/v.sql", "FROM |t")).Should().BeNull();
        (await client.AskAsync("textDocument/prepareRename", "user/v.sql", "|now")).Should().BeNull();

        // In its own project it can, and the user hears about the others.
        await client.RenameAsync("used/t.sql", "TABLE |t", "s");
        client.Notifications.Should().Contain(text => text.StartsWith("pgdt/renamePlaces", StringComparison.Ordinal) && text.Contains("user/v.sql", StringComparison.Ordinal));
        client.Diagnostics.Should().Contain("user/v.sql(1,40) PGDT2014");
    }

    [Fact]
    public async Task An_editor_that_creates_no_file_and_an_unknown_refactorlog_stop_a_rename()
    {
        await using var workspace = new TestWorkspace { HasLogs = false }.Project("p.pgproj").File("a.sql", Shop);
        var client = await workspace.ConnectAsync();
        (await client.Awaiting(it => it.RenameAsync("a.sql", "TABLE app.|orders", "x")).Should().ThrowAsync<RemoteInvocationException>()).Which.Message.Should().Contain("cannot create files");
        workspace.File("p.refactorlog.json", "{}");
        (await client.Awaiting(it => it.RenameAsync("a.sql", "TABLE app.|orders", "x")).Should().ThrowAsync<RemoteInvocationException>()).Which.Message.Should().Contain("the project does not have it");
        workspace.HasLogs = true;
        await client.FilesChangedAsync(("p.pgproj", 2));
        await client.SettleAsync();
        (await client.Awaiting(it => it.RenameAsync("a.sql", "TABLE app.|orders", "x")).Should().ThrowAsync<RemoteInvocationException>()).Which.Message.Should().Contain("cannot read the refactorlog");
    }

    [Fact]
    public async Task A_refactorlog_that_is_open_counts_as_it_is_shown()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("a.sql", Shop);
        var client = await workspace.ConnectAsync(capabilities: CanCreate.DeepClone());
        await client.RenameAsync("a.sql", "TABLE app.|orders", "x");
        var text = Read(workspace, "p.refactorlog.json");
        workspace.File("p.refactorlog.json", "");
        await client.OpenAsync("p.refactorlog.json", text);
        var edit = (await client.AskAsync("textDocument/rename", "a.sql", "TABLE app.|x", "y"))!["documentChanges"]![0]!["edits"]![0]!;
        ((string)edit["newText"]!).Should().Contain("app.orders").And.Contain("app.y");
        ((int)edit["range"]!["end"]!["line"]!).Should().Be(text.Count(character => character == '\n'));
    }

    [Fact]
    public async Task Edits_carry_the_version_of_open_documents()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("a.sql", Shop);
        var client = await workspace.ConnectAsync(capabilities: CanCreate.DeepClone());
        await client.OpenAsync("a.sql", Shop);
        await client.EditAsync("a.sql", (0, 0, 0, 0, ""));
        var edit = (await client.AskAsync("textDocument/rename", "a.sql", "TABLE app.|orders", "x"))!;
        edit["documentChanges"]!.AsArray().Select(change => (string?)change!["kind"] ?? change["textDocument"]!["version"]?.ToString() ?? "null").Should().Equal("create", "null", "2");
        workspace.Log.Dispose();
        Read(workspace, "server.log").Should().NotContain("orders");
    }

    [Fact]
    public async Task A_rename_and_its_opposite_give_the_same_text()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("a.sql", Shop + "\nCREATE INDEX total_ix ON app.orders (total);\nCREATE TYPE app.kind AS ENUM ('a', 'b');\nCREATE TABLE app.c (k app.kind DEFAULT 'a'::app.kind);\nCREATE FUNCTION app.f(k app.kind) RETURNS bigint LANGUAGE sql RETURN (SELECT count(*) FROM app.c WHERE c.k = f.k);\nCREATE VIEW app.g AS SELECT app.f('a');\n");
        var client = await workspace.ConnectAsync(capabilities: CanCreate.DeepClone());
        client.Diagnostics.Should().BeEmpty();
        var before = Read(workspace, "a.sql");
        foreach (var (place, name) in new[] { ("TABLE app.|orders", "orders"), ("|total numeric", "total"), ("TYPE app.|kind", "kind"), ("FUNCTION app.|f(", "f"), ("SCHEMA |app", "app"), ("VIEW app.|day", "day"), ("CONSTRAINT |orders_pk", "orders_pk"), ("(|k app.kind D", "k") })
        {
            var bar = place.IndexOf('|', StringComparison.Ordinal);
            await client.RenameAsync("a.sql", place, "zz");
            Read(workspace, "a.sql").Should().NotBe(before, place);
            await client.RenameAsync("a.sql", place[..(bar + 1)] + "zz", name);
            Read(workspace, "a.sql").Should().Be(before, place);
        }
    }

    private static string Read(TestWorkspace workspace, string path)
    {
        using var stream = new FileStream(workspace[path], FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return new StreamReader(stream).ReadToEnd();
    }

    private static string Log(TestWorkspace workspace) =>
        string.Join('\n', Refactorlog.Read(File.ReadAllBytes(workspace["p.refactorlog.json"]), "p", new())!.Operations.Select(operation => $"{operation.From} > {operation.To.Name}"));
}
