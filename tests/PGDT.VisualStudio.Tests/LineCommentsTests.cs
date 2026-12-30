using PGDT.VisualStudio.Editor;

namespace PGDT.VisualStudio.Tests;

[UnitTest]
public sealed class LineCommentsTests
{
    [Theory]
    [InlineData("SELECT 1;", "-- SELECT 1;")]
    [InlineData("  SELECT\n    1\n\n  ;", "  -- SELECT\n  --   1\n\n  -- ;")]
    [InlineData("-- a\nb", "-- -- a\n-- b")]
    [InlineData("\n", "\n")]
    public void Lines_become_a_comment(string before, string after)
    {
        Apply(before, LineComments.Comment).Should().Be(after);
        Apply(after, LineComments.Uncomment).Should().Be(before);
        Apply(before, LineComments.Toggle).Should().Be(after);
        Apply(after, LineComments.Toggle).Should().Be(before);
    }

    [Fact]
    public void A_mark_without_a_space_goes_away_too() => Apply("--a\n  --  b\nc", LineComments.Uncomment).Should().Be("a\n   b\nc");

    private static string Apply(string text, Func<IReadOnlyList<string>, List<(int Line, int Column, int Remove, string Insert)>> change)
    {
        var lines = text.Split('\n');
        foreach (var (line, column, remove, insert) in change(lines))
        {
            lines[line] = lines[line].Remove(column, remove).Insert(column, insert);
        }

        return string.Join('\n', lines);
    }
}
