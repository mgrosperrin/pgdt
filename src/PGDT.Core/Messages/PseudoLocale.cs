using System.Globalization;
using System.Text;

namespace PGDT.Core.Messages;

/// <summary>
/// A made-up language that shows what is not translatable: accented letters, longer text, and brackets around each
/// message. Text without them on a screen did not go through the catalog; a missing bracket means it was cut.
/// </summary>
public static class PseudoLocale
{
    /// <summary>The name to pass to <c>--locale</c>.</summary>
    public const string Name = "qps-ploc";

    private const string Plain = "aceinosuyzACEINOSUYZ";
    private const string Accented = "àçéîñôšûýžÀÇÉÎÑÔŠÛÝŽ";

    /// <summary>The culture.</summary>
    public static CultureInfo Culture { get; } = CultureInfo.GetCultureInfo(Name);

    /// <summary>Whether a culture is the pseudo-locale.</summary>
    public static bool Is(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return culture.Name.Equals(Name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Transforms the fixed part of a message; doubled vowels make it about a third longer.</summary>
    internal static string Transform(string text)
    {
        var result = new StringBuilder(text.Length * 2);
        foreach (var character in text)
        {
            var index = Plain.IndexOf(character, StringComparison.Ordinal);
            result.Append(index < 0 ? character : Accented[index]);
            if (character is 'a' or 'e' or 'i' or 'o' or 'u')
            {
                result.Append(Accented[index]);
            }
        }

        return result.ToString();
    }
}
