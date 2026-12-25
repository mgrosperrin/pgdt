using System.Text.Json.Nodes;
using PGDT.Text;
using StreamJsonRpc;

namespace PGDT.LanguageServer.Tests;

/// <summary>Whatever the user writes, and wherever they are, the server never spoils a file.</summary>
[UnitTest]
public class RandomTests
{
    private const string Script = """
        CREATE SCHEMA app;
        CREATE TABLE app.users (id int CONSTRAINT users_pk PRIMARY KEY, "Été 😀" text DEFAULT 'a''b');
        CREATE TABLE app.orders (id int, user_id int CONSTRAINT orders_fk REFERENCES app.users (id), total numeric CONSTRAINT positive CHECK (total > 0));
        CREATE INDEX orders_ix ON app.orders (user_id) INCLUDE (total);
        /* total */ CREATE VIEW app.paid AS SELECT o.user_id, sum(o.total) AS total FROM app.orders AS o JOIN app.users u ON u.id = o.user_id GROUP BY o.user_id;
        CREATE FUNCTION app.f(total numeric) RETURNS bigint LANGUAGE sql AS $$ SELECT count(*) FROM app.orders o WHERE o.total > f.total $$;
        COMMENT ON COLUMN app.orders.total IS 'total';
        """;

    private static readonly string[] Pieces = ["SELECT ", "(", ")", "'", "\"", "$$", ".", ",", ";", " FROM app.", " AS ", "\r\n", "to", "é😀", "--", "/*", "o.", "::", " WHERE "];

    [Fact]
    public async Task A_proposal_only_replaces_the_word_of_the_user()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("a.sql", Script).File("edit.sql", "");
        var client = await workspace.ConnectAsync();
        var random = new Random(23);
        var count = 0;
        for (var attempt = 0; attempt < 400; attempt++)
        {
            var text = Script[..random.Next(Script.Length)];
            text = Enumerable.Range(0, random.Next(4)).Aggregate(text, (before, _) => before.Insert(random.Next(before.Length + 1), Pieces[random.Next(Pieces.Length)]));
            var offset = random.Next(text.Length + 1);
            var answer = (await client.AskWhileWritingAsync("textDocument/completion", "edit.sql", text.Insert(offset, "|")))!["items"]!.AsArray();
            var source = SourceText.From(text);
            foreach (var item in answer)
            {
                count++;
                var range = item!["textEdit"]!["range"]!;
                var (start, end) = (At(source, range["start"]!), At(source, range["end"]!));
                var word = text[start..end];
                start.Should().BeLessThanOrEqualTo(offset, text);
                end.Should().BeGreaterThanOrEqualTo(offset, text);

                // One word, or one name between quotes that may not be finished.
                (word.StartsWith('"') || word.All(character => char.IsLetterOrDigit(character) || char.IsSurrogate(character) || character is '_' or '$')).Should().BeTrue($"{word} in {text}");
            }
        }

        count.Should().BeGreaterThan(1000);
    }

    [Fact]
    public async Task A_rename_gives_a_right_project_or_nothing()
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("a.sql", Script);
        var client = await workspace.ConnectAsync(capabilities: JsonNode.Parse("""{ "workspace": { "workspaceEdit": { "resourceOperations": ["create"] } } }"""));
        var random = new Random(23);
        var (done, refused) = (0, 0);
        for (var attempt = 0; attempt < 60; attempt++)
        {
            var before = await File.ReadAllTextAsync(workspace["a.sql"], TestContext.Current.CancellationToken);
            var lines = before[..random.Next(before.Length)].Split('\n');
            var name = random.Next(5) switch { 0 => "total", 1 => "\"Été\"", 2 => "users", 3 => $"n{attempt}", _ => "\"a \"\" b\"" };
            JsonNode edit;
            try
            {
                edit = (await client.CallAsync("textDocument/rename", new { textDocument = new { uri = workspace.Uri("a.sql") }, position = new { line = lines.Length - 1, character = lines[^1].Length }, newName = name }))!;
            }
            catch (RemoteInvocationException exception)
            {
                exception.ErrorCode.Should().Be(-32803);
                refused++;
                continue;
            }

            await client.ApplyAsync(edit);
            client.Diagnostics.Should().BeEmpty($"{name} at {lines.Length},{lines[^1].Length} of {before}");
            done += edit["documentChanges"]!.AsArray().Count > 0 ? 1 : 0;
        }

        done.Should().BeGreaterThan(5);
        refused.Should().BeGreaterThan(5);
    }

    private static int At(SourceText text, JsonNode position) => text.GetOffset(new((int)position["line"]!, (int)position["character"]!));
}
