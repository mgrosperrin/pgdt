using System.Globalization;
using System.Resources;

namespace PGDT.VisualStudio;

/// <summary>The texts of Texts.resx, in the language of Visual Studio.</summary>
internal static class Texts
{
    private static readonly ResourceManager Resources = new(typeof(Texts));

    public static string ScriptEditor => Get(nameof(ScriptEditor));

    public static string DatabaseReferences => Get(nameof(DatabaseReferences));

    public static string Extensions => Get(nameof(Extensions));

    public static string Roles => Get(nameof(Roles));

    public static string PackageFiles => Get(nameof(PackageFiles));

    public static string ReferenceWithMode(string name, string mode) => string.Format(CultureInfo.InvariantCulture, Get(nameof(ReferenceWithMode)), name, mode);

    // Here is the entry point that chooses the culture (ADR 0010): Visual Studio gives its own language to its threads.
#pragma warning disable RS0030
    private static string Get(string name) => Resources.GetString(name, CultureInfo.CurrentUICulture)!;
#pragma warning restore RS0030
}
