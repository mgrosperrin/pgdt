namespace PGDT.TestKit.Tests;

[UnitTest]
public sealed class SnapshotTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("pgdt-snapshots-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Sql_matches_its_accepted_copy() =>
        Snapshot.Sql("CREATE TABLE \"Été\" (\n    id uuid DEFAULT '3f2504e0-4f89-11d3-9a0c-0305e82c3301'\n);\n");

    [Fact]
    public void Json_matches_its_accepted_copy() => Snapshot.Json("""{"b":1,"a":"2026-12-24T00:00:00"}""");

    [Fact]
    public void Text_variants_have_their_own_copies()
    {
        Snapshot.Text("one\n", "first");
        Snapshot.Text("two\n", "second");
    }

    [Fact]
    public void A_new_snapshot_fails_and_leaves_the_received_text()
    {
        var failure = Compare("content");

        failure.Should().Contain("no accepted snapshot").And.Contain(Snapshot.AcceptEnvironmentVariable);
        File.ReadAllText(ReceivedPath).Should().Be("content");
        File.Exists(VerifiedPath).Should().BeFalse();
    }

    [Fact]
    public void A_difference_names_the_first_line_that_differs()
    {
        File.WriteAllText(VerifiedPath, "same\nold\n");

        Compare("same\nnew\n").Should().Contain("line 2").And.Contain("'old'").And.Contain("'new'");
    }

    [Theory]
    [InlineData("a\r\n", "\\r")]
    [InlineData("a", "end of text")]
    [InlineData("\uFEFFa\n", "\\uFEFF")]
    public void Differences_in_invisible_characters_are_detected_and_shown(string received, string shown)
    {
        File.WriteAllText(VerifiedPath, "a\n");

        Compare(received).Should().Contain(shown);
    }

    [Fact]
    public void Accepting_replaces_the_copy_and_removes_the_received_text()
    {
        File.WriteAllText(VerifiedPath, "old");
        Compare("new");

        Compare("new", accept: true).Should().BeNull();

        File.ReadAllText(VerifiedPath).Should().Be("new");
        File.Exists(ReceivedPath).Should().BeFalse();
        Compare("new").Should().BeNull();
    }

    [Fact]
    public void A_case_that_passes_keeps_the_received_text_of_one_that_failed()
    {
        File.WriteAllText(VerifiedPath, "same");

        Compare("changed").Should().NotBeNull();
        Compare("same").Should().BeNull();

        File.ReadAllText(ReceivedPath).Should().Be("changed");
    }

    [Fact]
    public void A_pass_removes_the_received_text_of_an_earlier_run()
    {
        File.WriteAllText(VerifiedPath, "same");
        File.WriteAllText(ReceivedPath, "left by an earlier run");

        Compare("same").Should().BeNull();

        File.Exists(ReceivedPath).Should().BeFalse();
    }

    private string VerifiedPath => Path.Combine(_folder, "T.verified.txt");

    private string ReceivedPath => Path.Combine(_folder, "T.received.txt");

    private string? Compare(string content, bool accept = false) =>
        Snapshot.Compare(content, _folder, "T", "txt", accept);
}
