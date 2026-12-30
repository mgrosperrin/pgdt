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

    public static string LanguageServer => Get(nameof(LanguageServer));

    public static string ServerPath => Get(nameof(ServerPath));

    public static string ServerPathDescription => Get(nameof(ServerPathDescription));

    public static string ServerLog => Get(nameof(ServerLog));

    public static string ServerLogDescription => Get(nameof(ServerLogDescription));

    public static string ServerCannotStart => Get(nameof(ServerCannotStart));

    public static string OtherServerVersion => Get(nameof(OtherServerVersion));

    public static string ReferenceWithMode(string name, string mode) => Get(nameof(ReferenceWithMode), name, mode);

    public static string NoProgram(string path) => Get(nameof(NoProgram), path);

    public static string ServerStarted(string path) => Get(nameof(ServerStarted), path);

    public static string ServerStopped(int code) => Get(nameof(ServerStopped), code);

    public static string SaveFirst(string files) => Get(nameof(SaveFirst), files);

    // Here is the entry point that chooses the culture (ADR 0010): Visual Studio gives its own language to its threads.
#pragma warning disable RS0030
    /// <summary>The language of Visual Studio, for the programs that it starts.</summary>
    public static string Language => CultureInfo.CurrentUICulture.Name;

    /// <summary>A text by its name, when there is one.</summary>
    public static string? Find(string name) => Resources.GetString(name, CultureInfo.CurrentUICulture);

    /// <summary>A text by its name.</summary>
    public static string Get(string name) => Find(name) ?? throw new MissingManifestResourceException(name);
#pragma warning restore RS0030

    /// <summary>A text by its name, with its values.</summary>
    public static string Get(string name, params object[] values) => string.Format(CultureInfo.InvariantCulture, Get(name), values);
}
