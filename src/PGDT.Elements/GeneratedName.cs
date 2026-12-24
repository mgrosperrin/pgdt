using System.Globalization;
using System.Text;
using PGDT.Core.Modeling;

namespace PGDT.Elements;

/// <summary>The names that PostgreSQL gives to what a script does not name (<c>ChooseRelationName</c>).</summary>
internal static class GeneratedName
{
    /// <summary>The first free name.</summary>
    /// <param name="first">Usually the name of the table.</param>
    /// <param name="second">Usually the name of the column, or <see langword="null"/>.</param>
    /// <param name="label">What it is for: <c>seq</c>, <c>pkey</c>.</param>
    /// <param name="isTaken">Whether something else has a name.</param>
    public static string Find(string first, string? second, string label, Func<string, bool> isTaken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var name = Make(first, second, attempt == 0 ? label : label + attempt.ToString(CultureInfo.InvariantCulture));
            if (!isTaken(name))
            {
                return name;
            }
        }
    }

    /// <summary>Puts the names of columns together (<c>ChooseIndexNameAddition</c>). What comes after 63 bytes does not count.</summary>
    public static string Join(IEnumerable<string> columns)
    {
        var result = "";
        foreach (var column in columns)
        {
            result += (result.Length == 0 ? "" : "_") + column;
            if (Encoding.UTF8.GetByteCount(result) > SqlIdentifier.MaximumBytes)
            {
                break;
            }
        }

        return result;
    }

    /// <summary>Joins the parts, and shortens the longest one until the name fits (<c>makeObjectName</c>).</summary>
    public static string Make(string first, string? second, string label)
    {
        var (firstBytes, secondBytes) = (Encoding.UTF8.GetByteCount(first), second is null ? 0 : Encoding.UTF8.GetByteCount(second));
        var available = SqlIdentifier.MaximumBytes - Encoding.UTF8.GetByteCount(label) - (second is null ? 1 : 2);
        while (firstBytes + secondBytes > available)
        {
            if (firstBytes > secondBytes)
            {
                firstBytes--;
            }
            else
            {
                secondBytes--;
            }
        }

        return string.Join('_', ((string?[])[Clip(first, firstBytes), second is null ? null : Clip(second, secondBytes), label]).OfType<string>());
    }

    /// <summary>The start of a text, without half a character at its end.</summary>
    private static string Clip(string text, int bytes)
    {
        var length = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Utf8SequenceLength > bytes)
            {
                break;
            }

            bytes -= rune.Utf8SequenceLength;
            length += rune.Utf16SequenceLength;
        }

        return text[..length];
    }
}
