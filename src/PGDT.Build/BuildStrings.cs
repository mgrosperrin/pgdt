using System.Resources;

namespace PGDT.Build;

/// <summary>
/// The texts of the tasks, in <c>BuildStrings.resx</c>. MSBuild chooses their language and separates the code from the text.
/// Everything else that a build says comes from the compiler.
/// </summary>
internal static class BuildStrings
{
    public const string WrongValue = nameof(WrongValue);
    public const string NoHost = nameof(NoHost);
    public const string NoPackage = nameof(NoPackage);
    public const string NoRuntime = nameof(NoRuntime);

    public static ResourceManager Resources { get; } = new("PGDT.Build.BuildStrings", typeof(BuildStrings).Assembly);
}
