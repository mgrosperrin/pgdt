using System.Text.RegularExpressions;

namespace PGDT.Deployment;

/// <summary>The variables <c>${Name}</c> of pre- and post-deployment scripts.</summary>
public static partial class ScriptVariables
{
    /// <summary>Whether a text can be the name of a variable.</summary>
    public static bool IsName(string text) => NamePattern().IsMatch(text);

    /// <summary>Gives the variables of a text their values.</summary>
    /// <param name="text">The text of a script.</param>
    /// <param name="values">The values, as they are written in SQL: nothing adds quotes.</param>
    /// <param name="used">Gets the names in the text.</param>
    /// <param name="undefined">Gets the names without a value.</param>
    internal static string Replace(string text, IReadOnlyDictionary<string, string> values, ISet<string> used, ISet<string> undefined) =>
        VariablePattern().Replace(text, match =>
        {
            // $${a}$$ is the text {a} between dollars: only an odd number of dollars starts a variable.
            var dollars = match.Groups[1].Length;
            if (dollars % 2 == 0)
            {
                return match.Value;
            }

            var name = match.Groups[2].Value;
            used.Add(name);
            if (values.TryGetValue(name, out var value))
            {
                return match.Value[..(dollars - 1)] + value;
            }

            undefined.Add(name);
            return match.Value;
        });

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"(\$+)\{([A-Za-z_][A-Za-z0-9_]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex VariablePattern();
}
