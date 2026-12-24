using System.Text;

namespace PGDT.Text.Tests;

[UnitTest]
public class SourceTextTests
{
    // 1, 2, 3 and 4 bytes in UTF-8; the last one is a surrogate pair in UTF-16.
    private const string Mixed = "aé€😀b";

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 3)]
    [InlineData(3, 6)]
    [InlineData(5, 10)]
    [InlineData(6, 11)]
    public void Character_and_utf8_offsets_convert_both_ways(int offset, int utf8Offset)
    {
        var text = SourceText.From(Mixed);

        text.GetUtf8Offset(offset).Should().Be(utf8Offset);
        text.GetOffsetFromUtf8(utf8Offset).Should().Be(offset);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(4, 2)]
    [InlineData(5, 2)]
    [InlineData(7, 3)]
    [InlineData(9, 3)]
    [InlineData(99, 6)]
    public void A_utf8_offset_inside_a_character_gives_its_start(int utf8Offset, int offset) =>
        SourceText.From(Mixed).GetOffsetFromUtf8(utf8Offset).Should().Be(offset);

    [Fact]
    public void Offsets_agree_with_the_encoder_on_random_text()
    {
        var random = new Random(20261224);
        string[] pieces = ["a", " ", "\r\n", "\n", "é", "ß", "€", "漢", "😀", "\ud83d", "\ude00", "0123456789"];
        for (var round = 0; round < 200; round++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(0, 700)).Select(_ => pieces[random.Next(pieces.Length)]));
            var source = SourceText.From(text);
            for (var probe = 0; probe < 20; probe++)
            {
                var offset = random.Next(0, text.Length + 1);
                if (offset > 0 && offset < text.Length && char.IsSurrogatePair(text[offset - 1], text[offset]))
                {
                    continue;
                }

                var expected = Encoding.UTF8.GetByteCount(text.AsSpan(0, offset));
                source.GetUtf8Offset(offset).Should().Be(expected);
                source.GetOffsetFromUtf8(expected).Should().Be(offset);
            }
        }
    }

    [Fact]
    public void Block_boundaries_are_exact()
    {
        // 256 and 512 characters: the text ends exactly where a block does.
        foreach (var length in new[] { 255, 256, 257, 511, 512, 513 })
        {
            var source = SourceText.From(new string('é', length));

            source.GetUtf8Offset(length).Should().Be(2 * length);
            source.GetOffsetFromUtf8(2 * length).Should().Be(length);
            source.GetOffsetFromUtf8(2 * (length - 1)).Should().Be(length - 1);
        }
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 0, 1)]
    [InlineData(3, 1, 0)]
    [InlineData(4, 1, 1)]
    [InlineData(5, 2, 0)]
    [InlineData(7, 3, 0)]
    [InlineData(8, 3, 1)]
    public void Lines_end_at_lf_crlf_and_lone_cr(int offset, int line, int character)
    {
        var text = SourceText.From("a\r\nb\nc\rd");

        text.LineCount.Should().Be(4);
        text.GetLinePosition(offset).Should().Be(new LinePosition(line, character));
        text.GetOffset(new LinePosition(line, character)).Should().Be(offset);
    }

    [Theory]
    [InlineData(0, "a")]
    [InlineData(1, "")]
    [InlineData(2, "b")]
    [InlineData(3, "")]
    public void A_line_span_leaves_out_the_line_break(int line, string expected)
    {
        var text = SourceText.From("a\r\n\r\nb\n");

        text.GetText(text.GetLineSpan(line)).Should().Be(expected);
    }

    [Fact]
    public void A_character_past_the_end_of_a_line_gives_the_end_of_the_line() =>
        SourceText.From("ab\r\ncd").GetOffset(new LinePosition(0, 99)).Should().Be(2);

    [Fact]
    public void An_empty_text_has_one_empty_line()
    {
        var text = SourceText.From("");

        text.LineCount.Should().Be(1);
        text.GetLinePosition(0).Should().Be(default(LinePosition));
        text.GetUtf8Offset(0).Should().Be(0);
        text.GetOffsetFromUtf8(3).Should().Be(0);
    }

    [Fact]
    public void Bytes_are_utf8_unless_a_utf16_mark_says_otherwise()
    {
        const string content = "é\r\n😀";

        SourceText.FromBytes(Encoding.UTF8.GetBytes(content)).Text.Should().Be(content);
        foreach (var encoding in new Encoding[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            SourceText.FromBytes([.. encoding.Preamble, .. encoding.GetBytes(content)]).Text.Should().Be(content);
        }
    }

    [Theory]
    [InlineData(new byte[] { 0x61, 0x62, 0xE9, 0x20 }, 2, "utf-8")]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0x61, 0xFF }, 4, "utf-8")]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x61, 0x00, 0x00, 0xD8, 0x61, 0x00 }, 6, "utf-16")]
    public void Invalid_bytes_are_refused_with_their_position(byte[] bytes, int position, string encoding)
    {
        var decode = () => SourceText.FromBytes(bytes);

        var exception = decode.Should().Throw<InvalidSourceEncodingException>().Which;
        exception.ByteOffset.Should().Be(position);
        exception.EncodingName.Should().Be(encoding);
    }

    [Fact]
    public void A_byte_order_mark_in_a_string_is_removed() =>
        SourceText.From("\uFEFFSELECT 1").Text.Should().Be("SELECT 1");
}
