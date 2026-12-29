namespace PGDT.LanguageServer.Tests;

/// <summary>Changes that come while something else goes on.</summary>
[UnitTest]
public class ChangeTests
{
    private const string Symbols = "textDocument/documentSymbol";

    [Fact]
    public async Task A_change_of_a_package_does_not_stop_the_evaluation()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("a.sql", "CREATE TABLE a (id int);");
        var client = await workspace.ConnectAsync();
        var gate = new TaskCompletionSource();
        workspace.Gate = gate.Task;

        await client.FilesChangedAsync(("p.pgproj", 2));
        await client.FilesChangedAsync(("p.refactorlog.json", 2));

        // Meanwhile, the project is as before.
        (await SymbolsAsync(workspace, client)).Should().Be("a");
        gate.SetResult();
        await client.SettleAsync();

        (await client.CallAsync("pgdt/projects"))!["projects"]![0]!["state"]!["id"]!.ToString().Should().Be("ready");
        (await SymbolsAsync(workspace, client)).Should().Be("a");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_file_that_another_program_writes_is_read_again(int change)
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("a.sql", "CREATE TABLE a (id int);");
        var client = await workspace.ConnectAsync();

        workspace.File("a.sql", "CREATE TABLE b (id int);");
        await client.FilesChangedAsync(("a.sql", change));

        await client.SettleAsync();
        (await SymbolsAsync(workspace, client)).Should().Be("b");
    }

    [Fact]
    public async Task What_changes_during_a_load_counts()
    {
        await using var workspace = new TestWorkspace().Project("user/user.pgproj", "used/obj/used.pgpac").File("user/v.sql", "CREATE VIEW v AS SELECT id FROM t;")
            .Project("used/used.pgproj").File("used/t.sql", "CREATE TABLE t (id int);");
        var client = await workspace.ConnectAsync();
        client.Diagnostics.Should().BeEmpty();
        for (var attempt = 0; attempt < 20; attempt++)
        {
            // From the first moments of the load to its end.
            var isRight = attempt % 2 == 1;
            workspace.File("user/v.sql", $"CREATE VIEW v AS SELECT id FROM t; -- {attempt}");
            await client.FilesChangedAsync(("user/user.pgproj", 2));
            await Task.Delay(attempt, TestContext.Current.CancellationToken);
            workspace.File("used/t.sql", isRight ? "CREATE TABLE t (id int);" : "CREATE TABLE t (key int);");
            await client.FilesChangedAsync(("used/t.sql", 2), ("user/v.sql", 2));
            await client.SettleAsync();
            client.Diagnostics.Contains("PGDT2036", StringComparison.Ordinal).Should().Be(!isRight, $"attempt {attempt} said: {client.Diagnostics}");
        }
    }

    [Fact]
    public async Task Each_session_has_its_documents()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("a.sql", "CREATE TABLE a (id int);");
        var (first, second) = (await workspace.ConnectAsync(), await workspace.ConnectAsync());
        await first.OpenAsync("a.sql", "CREATE TABLE b (id int);");
        await second.OpenAsync("a.sql", "CREATE TABLE a (id int);");
        await second.CloseAsync("a.sql");
        await second.SettleAsync();
        (await SymbolsAsync(workspace, first)).Should().Be("b");

        await first.EditAsync("a.sql", (0, 13, 0, 14, "bc"));
        (await SymbolsAsync(workspace, first)).Should().Be("bc");

        // A session that leaves does not keep its text.
        await first.DisposeAsync();
        await second.SettleAsync();
        (await SymbolsAsync(workspace, second)).Should().Be("a");
    }

    [Fact]
    public async Task A_folder_that_goes_takes_its_projects_and_scripts()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("in/a.sql", "CREATE TABLE a (id int);").File("b.sql", "CREATE TABLE b (a_id int REFERENCES a);")
            .Project("other/o.pgproj");
        var client = await workspace.ConnectAsync();
        client.Diagnostics.Should().Contain("PGDT2019");

        Directory.Delete(workspace["in"], recursive: true);
        Directory.Delete(workspace["other"], recursive: true);
        await client.FilesChangedAsync(("in", 3), ("other", 3));
        await client.SettleAsync();

        client.Diagnostics.Should().NotContain("PGDT2019").And.Contain("b.sql");
        (await client.CallAsync("pgdt/projects"))!["projects"]!.AsArray().Should().ContainSingle();
    }

    [Fact]
    public async Task Variables_are_not_columns()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("a.sql", """
            CREATE TABLE users (id int, name text);
            CREATE FUNCTION f(id int) RETURNS int LANGUAGE plpgsql AS $$
            DECLARE name text;
            BEGIN
                SELECT users.name INTO name FROM users WHERE users.id = f.id;
                RETURN id;
            END $$;
            CREATE VIEW v AS SELECT o.id FROM users AS o WHERE EXISTS (SELECT 1 FROM orders AS o WHERE o.id = 1);
            CREATE TABLE orders (id int);
            """);
        var client = await workspace.ConnectAsync();
        const string Definition = "textDocument/definition";

        foreach (var place in new[] { "f(|id int", "DECLARE |name", "INTO |name", "= f.|id", "RETURN |id" })
        {
            (await client.PlacesAsync(Definition, "a.sql", place)).Should().BeEmpty(place);
        }

        (await client.PlacesAsync(Definition, "a.sql", "users.|name INTO")).Should().Be("a.sql(1,29)");
        (await client.PlacesAsync(Definition, "a.sql", "users.|id = f")).Should().Be("a.sql(1,21)");
        (await client.PlacesAsync(Definition, "a.sql", "SELECT o.|id")).Should().Be("a.sql(1,21)");
        (await client.PlacesAsync(Definition, "a.sql", "WHERE o.|id")).Should().Be("a.sql(9,22)");
    }

    private static async Task<string> SymbolsAsync(TestWorkspace workspace, TestClient client) =>
        string.Join(' ', (await client.CallAsync(Symbols, new { textDocument = new { uri = workspace.Uri("a.sql") } }))!.AsArray().Select(symbol => ((string)symbol!["name"]!).Replace("public.", "", StringComparison.Ordinal)));
}
