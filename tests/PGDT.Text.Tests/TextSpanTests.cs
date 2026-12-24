namespace PGDT.Text.Tests;

[UnitTest]
public class TextSpanTests
{
    [Fact]
    public void A_span_contains_its_start_and_not_its_end()
    {
        var span = TextSpan.FromBounds(2, 5);

        span.Length.Should().Be(3);
        span.Contains(1).Should().BeFalse();
        span.Contains(2).Should().BeTrue();
        span.Contains(4).Should().BeTrue();
        span.Contains(5).Should().BeFalse();
    }

    [Theory]
    [InlineData(0, 2, false)]
    [InlineData(0, 3, true)]
    [InlineData(3, 1, true)]
    [InlineData(5, 2, false)]
    [InlineData(3, 0, false)]
    public void Spans_overlap_when_they_share_a_character(int start, int length, bool expected) =>
        TextSpan.FromBounds(2, 5).OverlapsWith(new TextSpan(start, length)).Should().Be(expected);

    [Fact]
    public void A_negative_length_is_refused()
    {
        var create = () => TextSpan.FromBounds(5, 2);

        create.Should().Throw<ArgumentOutOfRangeException>();
    }
}
