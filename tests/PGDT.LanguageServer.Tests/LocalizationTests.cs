using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PGDT.LanguageServer.Tests;

/// <summary>What an editor shows is in its language: two clients that ask the same only get the same names, code and ids.</summary>
[UnitTest]
public sealed partial class LocalizationTests
{
    private const string Script = """
        CREATE SCHEMA app;
        CREATE TABLE app.users (id serial PRIMARY KEY, name text NOT NULL);
        CREATE TABLE public.known (id int);
        CREATE FUNCTION app.name_of(id int, format text DEFAULT 'x') RETURNS text LANGUAGE sql AS 'SELECT name FROM app.users WHERE users.id = name_of.id';
        CREATE VIEW app.v AS SELECT app.name_of(1) AS x FROM users, public.known;
        CREATE VIEW app.w AS SELECT missing FROM app.users, missing;
        CREATE TABLE app.t (a color);
        DROP TABLE app.users;
        """;

    [Fact]
    public async Task Nothing_that_people_read_is_the_same_in_two_languages()
    {
        await using var workspace = new TestWorkspace().Project("shop.pgproj").File("a.sql", Script).File("edit.sql", "");
        var capabilities = JsonNode.Parse("""{ "workspace": { "workspaceEdit": { "resourceOperations": ["create"] } } }""")!;
        var english = await workspace.ConnectAsync("en-US", capabilities.DeepClone());
        var other = await workspace.ConnectAsync("qps-ploc", capabilities.DeepClone());

        var texts = 0;
        await CompareAsync(client => Task.FromResult<JsonNode?>(client.RawDiagnostics("a.sql").DeepClone()));
        foreach (var place in new[] { "app.|users (", "app.|name_of(1)", "FROM |users,", "|public.known;", "|missing;", "a |color", "id |serial", "|DROP TABLE" })
        {
            foreach (var method in new[] { "hover", "codeAction", "definition", "references", "signatureHelp", "documentSymbol", "foldingRange" })
            {
                await CompareAsync(client => client.AskAsync($"textDocument/{method}", "a.sql", place));
            }
        }

        foreach (var text in new[] { "|", "CREATE |", "CREATE TABLE t (id |", "SELECT * FROM |", "SELECT app.name_of(|", "GRANT |", "CREATE TABLE t (id int REFERENCES |" })
        {
            await CompareAsync(client => client.AskWhileWritingAsync("textDocument/completion", "edit.sql", text));
            await CompareAsync(client => client.AskWhileWritingAsync("textDocument/signatureHelp", "edit.sql", text));
        }

        await CompareAsync(client => client.CallAsync("workspace/symbol", new { query = "app" }));
        await CompareAsync(client => client.CallAsync("pgdt/projects"));
        await CompareAsync(client => client.CallAsync("pgdt/projectModel", new { project = workspace.Uri("shop.pgproj") }));
        await CompareAsync(client => client.CallAsync("pgdt/buildStatus", new { project = workspace.Uri("shop.pgproj") }));
        texts.Should().BeGreaterThan(50);

        async Task CompareAsync(Func<TestClient, Task<JsonNode?>> ask)
        {
            await english.SettleAsync();
            var first = await ask(english);
            await other.SettleAsync();
            var second = await ask(other);
            Same(first, second).Should().BeEmpty();
        }

        IEnumerable<string> Same(JsonNode? first, JsonNode? second)
        {
            switch (first, second)
            {
                case (JsonObject one, JsonObject two):
                    return [.. one.Where(item => two.ContainsKey(item.Key) && !IsCode(item.Key)).SelectMany(item => Same(item.Value, two[item.Key]))];
                case (JsonArray one, JsonArray two):
                    one.Count.Should().Be(two.Count);
                    return [.. one.Zip(two).SelectMany(item => Same(item.First, item.Second))];
                case (JsonValue one, JsonValue two) when one.GetValueKind() == System.Text.Json.JsonValueKind.String:
                    texts += one.ToString() == two.ToString() ? 0 : 1;
                    return one.ToString() == two.ToString() && Sentence().IsMatch(Code().Replace(one.ToString(), "")) ? [one.GetPath() + ": " + one] : [];
                default:
                    return [];
            }
        }
    }

    /// <summary>What goes in a file, and what the client gives back.</summary>
    private static bool IsCode(string field) => field is "id" or "newText" or "insertText" or "filterText" or "sortText" or "uri" or "href" or "script";

    /// <summary>In a hover, the SQL of what is there.</summary>
    [GeneratedRegex("```sql.*?```", RegexOptions.Singleline)]
    private static partial Regex Code();

    /// <summary>A capital letter, then words in small letters. Keywords of SQL are in capital letters, and types in small ones.</summary>
    [GeneratedRegex(@"\p{Lu}\p{Ll}+[ .]|^(table|view|function|schema|column|keyword|constraint|index)$")]
    private static partial Regex Sentence();
}
