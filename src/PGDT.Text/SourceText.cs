using System.Text;

namespace PGDT.Text;

/// <summary>
/// An immutable text with the conversions between the three ways of naming a place in it: character offsets
/// (UTF-16 code units), UTF-8 byte offsets (what the PostgreSQL parser reports), and lines and characters.
/// </summary>
/// <remarks>Thread-safe. The indexes are built on first use and take time proportional to the text once.</remarks>
public sealed class SourceText
{
    // One recorded UTF-8 offset every so many characters: a conversion reads at most one such block.
    private const int BlockLength = 256;

    private readonly Lazy<int[]> _lineStarts;
    private readonly Lazy<int[]?> _utf8BlockStarts;

    private SourceText(string text)
    {
        Text = text;
        _lineStarts = new(() => FindLineStarts(text));
        _utf8BlockStarts = new(() => FindUtf8BlockStarts(text));
    }

    /// <summary>The characters, without any byte order mark.</summary>
    public string Text { get; }

    /// <summary>The number of characters.</summary>
    public int Length => Text.Length;

    /// <summary>The number of lines. A text always has at least one, and one more after a final line break.</summary>
    public int LineCount => _lineStarts.Value.Length;

    /// <summary>Wraps a string. A leading byte order mark is removed.</summary>
    public static SourceText From(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new(text.StartsWith('\uFEFF') ? text[1..] : text);
    }

    /// <summary>
    /// Decodes the content of a file: UTF-8, or UTF-16 when it starts with a UTF-16 byte order mark.
    /// </summary>
    /// <exception cref="InvalidSourceEncodingException">The bytes are not valid in that encoding.</exception>
    public static SourceText FromBytes(ReadOnlySpan<byte> bytes)
    {
        Encoding encoding = bytes switch
        {
            [0xFF, 0xFE, ..] => new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
            [0xFE, 0xFF, ..] => new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
            _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true),
        };
        var preambleLength = bytes.StartsWith(encoding.Preamble) ? encoding.Preamble.Length : 0;

        try
        {
            return new(encoding.GetString(bytes[preambleLength..]));
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidSourceEncodingException(
                encoding.WebName, preambleLength + Math.Max(0, exception.Index), exception);
        }
    }

    /// <summary>The characters of a span.</summary>
    public string GetText(TextSpan span) => Text.Substring(span.Start, span.Length);

    /// <summary>Converts a character offset, from zero to <see cref="Length"/>, to a line and character.</summary>
    public LinePosition GetLinePosition(int offset)
    {
        CheckOffset(offset);
        var line = Array.BinarySearch(_lineStarts.Value, offset);
        line = line >= 0 ? line : ~line - 1;
        return new(line, offset - _lineStarts.Value[line]);
    }

    /// <summary>Converts a span to lines and characters.</summary>
    public LinePositionSpan GetLinePositionSpan(TextSpan span) =>
        new(GetLinePosition(span.Start), GetLinePosition(span.End));

    /// <summary>
    /// Converts a line and character to a character offset. A character past the end of the line gives the end of
    /// the line, before its line break, as the Language Server Protocol asks.
    /// </summary>
    public int GetOffset(LinePosition position)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position.Character, nameof(position));
        var line = GetLineSpan(position.Line);
        return Math.Min(line.Start + position.Character, line.End);
    }

    /// <summary>The span of a line, counted from zero, without its line break.</summary>
    public TextSpan GetLineSpan(int line)
    {
        var starts = _lineStarts.Value;
        ArgumentOutOfRangeException.ThrowIfNegative(line);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(line, starts.Length);

        if (line == starts.Length - 1)
        {
            return TextSpan.FromBounds(starts[line], Length);
        }

        var end = starts[line + 1] - 1;
        if (end > starts[line] && Text[end] == '\n' && Text[end - 1] == '\r')
        {
            end--;
        }

        return TextSpan.FromBounds(starts[line], end);
    }

    /// <summary>Converts a character offset to an offset in the UTF-8 form of the text.</summary>
    public int GetUtf8Offset(int offset)
    {
        CheckOffset(offset);
        if (_utf8BlockStarts.Value is not { } blocks)
        {
            return offset;
        }

        var block = offset / BlockLength;
        var utf8Offset = blocks[block];
        for (var index = block * BlockLength; index < offset; index++)
        {
            utf8Offset += Utf8Length(Text, index);
        }

        return utf8Offset;
    }

    /// <summary>
    /// Converts an offset in the UTF-8 form of the text to a character offset. An offset inside a character gives the
    /// start of that character, and one past the end gives the end.
    /// </summary>
    public int GetOffsetFromUtf8(int utf8Offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(utf8Offset);
        if (_utf8BlockStarts.Value is not { } blocks)
        {
            return Math.Min(utf8Offset, Length);
        }

        var block = Array.BinarySearch(blocks, utf8Offset);
        block = block >= 0 ? block : ~block - 1;
        var offset = block * BlockLength;
        var position = blocks[block];
        while (offset < Length)
        {
            position += Utf8Length(Text, offset);
            if (position > utf8Offset)
            {
                // The two halves of a surrogate pair are one character.
                return IsPairEnd(Text, offset) ? offset - 1 : offset;
            }

            offset++;
        }

        return Length;
    }

    /// <summary>The text itself.</summary>
    public override string ToString() => Text;

    private void CheckOffset(int offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, Length);
    }

    private static int[] FindLineStarts(string text)
    {
        List<int> starts = [0];
        for (var index = 0; index < text.Length; index++)
        {
            // LF, CRLF and a lone CR all end a line, in editors as in the PostgreSQL scanner.
            if (text[index] == '\n' || (text[index] == '\r' && !(index + 1 < text.Length && text[index + 1] == '\n')))
            {
                starts.Add(index + 1);
            }
        }

        return [.. starts];
    }

    /// <summary>Returns <see langword="null"/> when the text is ASCII, where both offsets are equal.</summary>
    private static int[]? FindUtf8BlockStarts(string text)
    {
        if (Ascii.IsValid(text))
        {
            return null;
        }

        var blocks = new int[(text.Length / BlockLength) + 1];
        var utf8Offset = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (index % BlockLength == 0)
            {
                blocks[index / BlockLength] = utf8Offset;
            }

            utf8Offset += Utf8Length(text, index);
        }

        if (text.Length % BlockLength == 0)
        {
            blocks[^1] = utf8Offset;
        }

        return blocks;
    }

    /// <summary>
    /// The bytes that the character at an index adds to the UTF-8 form. A surrogate pair takes four: they are counted
    /// on its second half. A lone surrogate becomes U+FFFD, which takes three.
    /// </summary>
    private static int Utf8Length(string text, int index) => text[index] switch
    {
        < '\u0080' => 1,
        < '\u0800' => 2,
        _ when IsPairStart(text, index) => 0,
        _ when IsPairEnd(text, index) => 4,
        _ => 3,
    };

    private static bool IsPairStart(string text, int index) =>
        index + 1 < text.Length && char.IsSurrogatePair(text[index], text[index + 1]);

    private static bool IsPairEnd(string text, int index) =>
        index > 0 && char.IsSurrogatePair(text[index - 1], text[index]);
}
