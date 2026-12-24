using System.Globalization;

namespace PGDT.TestKit;

/// <summary>Runs code under an ambient culture, to prove that the result does not depend on it.</summary>
public static class AmbientCulture
{
    /// <summary>Cultures that write numbers, sort or change case in another way than English.</summary>
    public static IReadOnlyList<string> Names { get; } = ["en-US", "fr-FR", "tr-TR"];

    /// <summary>Runs code once under each of <see cref="Names"/> and returns the results, in the same order.</summary>
    public static IReadOnlyList<T> ForEach<T>(Func<T> run)
    {
        ArgumentNullException.ThrowIfNull(run);
#pragma warning disable RS0030 // Switching the ambient culture is the purpose of this class.
        var (culture, uiCulture) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            return
            [
                .. Names.Select(name =>
                {
                    CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
                    return run();
                }),
            ];
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, uiCulture);
        }
#pragma warning restore RS0030
    }
}
