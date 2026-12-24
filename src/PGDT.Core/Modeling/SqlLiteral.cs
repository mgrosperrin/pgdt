using System.Globalization;

namespace PGDT.Core.Modeling;

/// <summary>Writes texts in generated SQL. The only way to do it: a text can have any character.</summary>
public static class SqlLiteral
{
    /// <summary>
    /// A text in quotes, or <c>NULL</c>. Backslashes stay as they are: a Deployment script sets
    /// <c>standard_conforming_strings</c>.
    /// </summary>
    public static string Quote(string? text) => text is null ? "NULL" : $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";

    /// <summary>A text between dollars, such as the body of a function, with a tag that the text does not have.</summary>
    /// <param name="text">The text, which stays as it is.</param>
    /// <param name="tag">The tag, which gets a number if the text already has it.</param>
    public static string DollarQuote(string text, string tag = "pgdt")
    {
        ArgumentNullException.ThrowIfNull(text);
        var free = tag;

        // The text cannot contain "$tag", even at its end, where the closing dollar would complete it.
        for (var number = 1; text.Contains($"${free}", StringComparison.Ordinal); number++)
        {
            free = tag + number.ToString(CultureInfo.InvariantCulture);
        }

        return $"${free}${text}${free}$";
    }
}
