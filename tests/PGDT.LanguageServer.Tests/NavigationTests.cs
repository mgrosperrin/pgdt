using System.Text.Json.Nodes;
using PGDT.Core.Messages;

namespace PGDT.LanguageServer.Tests;

/// <summary>What a client asks about a place in a script.</summary>
[UnitTest]
public class NavigationTests
{
    private const string Definition = "textDocument/definition";
    private const string References = "textDocument/references";

    private const string Tables = """
        CREATE SCHEMA app;

        -- Who can log in.
        CREATE TABLE app.users (
            id bigint CONSTRAINT users_key PRIMARY KEY,
            "Full Name" text NOT NULL
        );
        COMMENT ON TABLE app.users IS 'All [the](http://x) people';

        CREATE TABLE app.orders (
            id bigint CONSTRAINT orders_key PRIMARY KEY,
            user_id bigint CONSTRAINT orders_user REFERENCES app.users (id)
        );
        """;

    private const string Routines = """
        CREATE FUNCTION app.name_of(user_id bigint) RETURNS text LANGUAGE sql STABLE AS $body$
            SELECT u."Full Name"
            FROM app.users AS u
            WHERE u.id = user_id;
        $body$;

        CREATE VIEW app.report AS
        SELECT o.id, u.id AS owner, app.name_of(u.id) AS name, lower(u."Full Name") AS small
        FROM app.orders o JOIN app.users u ON u.id = o.user_id;
        """;

    [Theory]
    // A table, a schema, columns with an alias, a function.
    [InlineData("routines.sql", "JOIN app.|users", "tables.sql(4,14)")]
    [InlineData("routines.sql", "JOIN |app.users", "tables.sql(1,15)")]
    [InlineData("routines.sql", "SELECT o.|id", "tables.sql(11,5)")]
    [InlineData("routines.sql", "u.|id AS owner", "tables.sql(5,5)")]
    [InlineData("routines.sql", "o.|user_id;", "tables.sql(12,5)")]
    [InlineData("routines.sql", "app.name|_of(u.id)", "routines.sql(1,17)")]
    // In a body, and a name with quotes.
    [InlineData("routines.sql", "FROM app.|users AS u", "tables.sql(4,14)")]
    [InlineData("routines.sql", "u.\"Full| Name\"\n", "tables.sql(6,5)")]
    [InlineData("routines.sql", "lower(u.|\"Full Name\")", "tables.sql(6,5)")]
    // A definition is where it is.
    [InlineData("tables.sql", "app.|orders", "tables.sql(10,14)")]
    [InlineData("tables.sql", "users (|id)", "tables.sql(5,5)")]
    // The compiler does not say where these are.
    [InlineData("tables.sql", "TABLE app.|users IS", "tables.sql(4,14)")]
    [InlineData("rights.sql", "app.users.|id", "tables.sql(5,5)")]
    [InlineData("rights.sql", "ON |app.orders", "tables.sql(1,15)")]
    [InlineData("rights.sql", "app.|orders", "tables.sql(10,14)")]
    // Nothing: a keyword, and what PostgreSQL has.
    [InlineData("tables.sql", "CREATE| TABLE", "")]
    [InlineData("routines.sql", "low|er(", "")]
    public async Task A_name_leads_to_its_definition(string path, string text, string expected)
    {
        await using var workspace = Example();
        var client = await workspace.ConnectAsync();
        client.Diagnostics.Should().BeEmpty();

        (await client.PlacesAsync(Definition, path, text)).Should().Be(expected);
    }

    [Fact]
    public async Task All_the_uses_of_an_element_are_found()
    {
        await using var workspace = Example();
        var client = await workspace.ConnectAsync();

        (await client.PlacesAsync(References, "tables.sql", "app.|users")).Should().Be("rights.sql(1,23) routines.sql(3,14) routines.sql(9,28) tables.sql(4,18) tables.sql(8,22) tables.sql(12,58)");
        (await client.PlacesAsync(References, "tables.sql", "users (\n    |id")).Should().Be("rights.sql(1,29) routines.sql(4,13) routines.sql(8,16) routines.sql(8,43) routines.sql(9,41) tables.sql(5,5) tables.sql(12,65)");
        (await client.PlacesAsync(References, "routines.sql", "app.|name_of(u")).Should().Be("routines.sql(1,21) routines.sql(8,33)");
        (await client.PlacesAsync(References, "tables.sql", "bigint")).Should().BeEmpty();
    }

    [Fact]
    public async Task Bodies_of_every_language_have_names()
    {
        await using var workspace = Example().File("body.sql", """
            CREATE FUNCTION app.purge(IN days int) RETURNS void LANGUAGE plpgsql AS $$
            BEGIN
                DELETE FROM app.orders WHERE app.orders.id = days;
                PERFORM app.name_of(1);
            END
            $$;
            CREATE FUNCTION app.short() RETURNS bigint LANGUAGE sql AS 'SELECT id FROM app.users';
            """);
        var client = await workspace.ConnectAsync();
        client.Diagnostics.Should().BeEmpty();

        (await client.PlacesAsync(Definition, "body.sql", "FROM app.|orders")).Should().Be("tables.sql(10,14)");
        (await client.PlacesAsync(Definition, "body.sql", "orders.|id")).Should().Be("tables.sql(11,5)");
        (await client.PlacesAsync(Definition, "body.sql", "PERFORM app.|name_of")).Should().Be("routines.sql(1,17)");
        (await client.PlacesAsync(Definition, "body.sql", "app.|users'")).Should().Be("tables.sql(4,14)");
    }

    [Fact]
    public async Task Definitions_and_uses_cross_projects()
    {
        await using var workspace = new TestWorkspace().Project("shell/shell.pgproj").File("shell/users.sql", "CREATE TABLE users (id int);")
            .Project("plugin/plugin.pgproj", "shell/bin/shell.pgpac").File("plugin/v.sql", "CREATE VIEW v AS SELECT id FROM users;")
            .Project("other/other.pgproj").File("other/users.sql", "CREATE TABLE users (id int); CREATE VIEW v AS SELECT id FROM users;");
        var client = await workspace.ConnectAsync();

        (await client.PlacesAsync(Definition, "plugin/v.sql", "users")).Should().Be("shell/users.sql(1,14)");
        (await client.PlacesAsync(References, "shell/users.sql", "users")).Should().Be("plugin/v.sql(1,33) shell/users.sql(1,14)");
        (await client.PlacesAsync(References, "plugin/v.sql", "|id")).Should().Be("plugin/v.sql(1,25) shell/users.sql(1,21)");
        (await client.HoverAsync("plugin/v.sql", "users")).Should().Contain("Package: shell");
    }

    [Fact]
    public async Task What_a_package_defines_opens_in_a_document_of_its_own()
    {
        await using var workspace = new TestWorkspace().Project("shell/shell.pgproj").File("shell/les tables/users.sql", "-- Été\nCREATE TABLE users (id int);")
            .Project("plugin/plugin.pgproj", "shell/bin/shell.pgpac").File("plugin/v.sql", "CREATE VIEW v AS SELECT id FROM users;");
        await using (var other = new Workspace(workspace, _ => { }))
        {
            other.AddFolder(workspace["shell"]);
            var shell = (await other.FindAsync(workspace["shell/shell.pgproj"], TestContext.Current.CancellationToken))!;
            workspace.File("shell/bin/shell.pgpac", "");
            await File.WriteAllBytesAsync(workspace["shell/bin/shell.pgpac"], PGDT.Package.PackageWriter.Write(shell.Loaded.ToPackage(shell.Result)), TestContext.Current.CancellationToken);
        }

        File.Delete(workspace["shell/shell.pgproj"]);
        var client = await workspace.ConnectAsync();

        client.Diagnostics.Should().BeEmpty();
        var place = (await client.AskAsync(Definition, "plugin/v.sql", "users"))!.AsArray().Single()!;
        place["uri"]!.ToString().Should().Be("pgdt-package:/shell/les%20tables/users.sql");
        place["range"]!["start"]!["line"]!.ToString().Should().Be("1");
        (await client.CallAsync("pgdt/document", new { uri = place["uri"]!.ToString() }))!["text"]!.ToString().Should().Be("-- Été\nCREATE TABLE users (id int);");
        foreach (var wrong in new[] { "pgdt-package:/shell/other.sql", "pgdt-package:/other/users.sql", "pgdt-package:/shell/../../plugin/v.sql", workspace.Uri("plugin/v.sql"), "nonsense" })
        {
            (await client.CallAsync("pgdt/document", new { uri = wrong })).Should().BeNull(wrong);
        }
    }

    [Theory]
    [InlineData("tables.sql", "app.|users", "table")]
    [InlineData("routines.sql", "SELECT o.|id", "column")]
    [InlineData("routines.sql", "app.|name_of(u", "function")]
    [InlineData("routines.sql", "app.|report", "view")]
    [InlineData("routines.sql", "|lower(", "built-in function")]
    [InlineData("tables.sql", "|text", "built-in type")]
    [InlineData("routines.sql", "|app.users u", "schema")]
    public async Task Hover_describes_an_element(string path, string text, string variant)
    {
        await using var workspace = Example();
        var client = await workspace.ConnectAsync();

        Snapshot.Text((await client.HoverAsync(path, text))!, variant.Replace(' ', '-'));
    }

    [Fact]
    public async Task Hover_speaks_the_language_of_the_client()
    {
        await using var workspace = Example();
        var client = await workspace.ConnectAsync("qps-ploc");
        var english = await workspace.ConnectAsync("xx-invalid-tag-that-is-too-long");

        (await client.HoverAsync("tables.sql", "app.|users")).Should().Contain("**\\[").And.Contain("app.users (");
        (await english.HoverAsync("tables.sql", "app.|users")).Should().Contain("**table**");
        PseudoLocale.Culture.Name.Should().BeEquivalentTo("qps-ploc");
    }

    [Fact]
    public async Task An_outline_has_the_elements_of_the_file_and_their_parts()
    {
        await using var workspace = Example().File("more.sql", "CREATE POLICY only_own ON app.users USING (id = 1);\nCREATE INDEX i ON app.users (id);\n");
        var client = await workspace.ConnectAsync();

        Snapshot.Text(await OutlineAsync("tables.sql") + await OutlineAsync("routines.sql") + await OutlineAsync("more.sql"));

        async Task<string> OutlineAsync(string path) => $"{path}\n" + Show((await client.AskAsync("textDocument/documentSymbol", path, ""))!.AsArray(), "  ");

        static string Show(JsonArray symbols, string indent) => string.Concat(symbols.Select(symbol =>
            $"{indent}{symbol!["name"]} [{symbol["detail"]}, {symbol["kind"]}] {Range(symbol["range"]!)} {Range(symbol["selectionRange"]!)}\n{(symbol["children"] is JsonArray children ? Show(children, indent + "  ") : "")}"));

        static string Range(JsonNode range) => $"{range["start"]!["line"]}:{range["start"]!["character"]}-{range["end"]!["line"]}:{range["end"]!["character"]}";
    }

    [Theory]
    [InlineData("USERS", "app.users app.users.users_key")]
    [InlineData("table app", "app.orders app.users")]
    [InlineData("user_id", "app.orders.user_id")]
    [InlineData("function", "app.name_of(bigint)")]
    [InlineData("nothing", "")]
    public async Task Elements_are_found_by_name_and_kind(string query, string expected)
    {
        await using var workspace = Example();
        var client = await workspace.ConnectAsync();

        var found = (await client.CallAsync("workspace/symbol", new { query }))!.AsArray();
        string.Join(' ', found.Select(symbol => symbol!["name"]!.ToString())).Should().Be(expected);
    }

    [Fact]
    public async Task Statements_bodies_and_comments_fold()
    {
        await using var workspace = Example().File("notes.sql", "/* One\ntwo */\nCREATE SCHEMA x;\n");
        var client = await workspace.ConnectAsync();

        (await FoldsAsync("routines.sql")).Should().Be("0-4 6-8");
        (await FoldsAsync("notes.sql")).Should().Be("0-1comment");

        async Task<string> FoldsAsync(string path) => string.Join(' ', (await client.AskAsync("textDocument/foldingRange", path, ""))!.AsArray().Select(fold => $"{fold!["startLine"]}-{fold["endLine"]}{fold["kind"]}"));
    }

    private static TestWorkspace Example() => new TestWorkspace().Project("shop.pgproj").File("tables.sql", Tables).File("routines.sql", Routines)
        .File("rights.sql", "COMMENT ON COLUMN app.users.id IS 'x';\nGRANT SELECT ON app.orders TO PUBLIC;\n");
}
