namespace PGDT.LanguageServer.Tests;

[UnitTest]
public class SignatureTests
{
    [Theory]
    [InlineData("SELECT app.total(|", "total([user_id integer], day date) → numeric")]
    [InlineData("SELECT app.total((1 + 2), |)", "total(user_id integer, [day date]) → numeric")]
    [InlineData("SELECT app.total(abs(1), |", "total(user_id integer, [day date]) → numeric")]
    [InlineData("SELECT * FROM app.total(1) WHERE |", null)]
    [InlineData("CREATE FUNCTION app.total(|", null)]
    [InlineData("SELECT unheard(|", null)]
    [InlineData("SELECT lower(|", "lower([text]) → text")]
    [InlineData("INSERT INTO app.t (|", null)]
    public async Task The_argument_where_the_user_is_shows(string text, string? expected)
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("a.sql", """
            CREATE SCHEMA app; CREATE TABLE app.t (id int);
            CREATE FUNCTION app.total(user_id int, day date) RETURNS numeric LANGUAGE sql RETURN 1;
            COMMENT ON FUNCTION app.total(int, date) IS 'What a user owes.';
            """).File("edit.sql", "");
        var client = await workspace.ConnectAsync();
        var help = await client.AskWhileWritingAsync("textDocument/signatureHelp", "edit.sql", text);
        if (help is null)
        {
            expected.Should().BeNull();
            return;
        }

        var signature = help["signatures"]![(int)help["activeSignature"]!]!;
        var label = (string)signature["label"]!;
        var argument = signature["parameters"]!.AsArray().ElementAtOrDefault((int)help["activeParameter"]!)?["label"];
        (argument is null ? label : label.Insert((int)argument[1]!, "]").Insert((int)argument[0]!, "[")).Should().Be(expected);
    }
}
