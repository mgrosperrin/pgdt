using System.Security.Cryptography;
using System.Text;

namespace PGDT.VisualStudio.Editor;

/// <summary>Copies of the scripts of Packages, to show them in an editor that only knows files.</summary>
internal static class PackageScripts
{
    /// <summary>Writes a copy that nobody can change by mistake.</summary>
    /// <param name="uri">The address of the script, which gives its name.</param>
    /// <param name="text">What it has.</param>
    /// <returns>The path of the copy.</returns>
    public static string Write(string uri, string text)
    {
        using var hash = SHA256.Create();
        var id = string.Concat(hash.ComputeHash(Encoding.UTF8.GetBytes(uri + "\n" + text)).Take(8).Select(part => part.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
        var path = Path.Combine(Path.GetTempPath(), "pgdt-packages", id, Path.GetFileNameWithoutExtension(new Uri(uri).LocalPath) + ScriptContentType.PackageExtension);
        // The same address with the same text has the same path: the file never changes.
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            File.SetAttributes(path, FileAttributes.ReadOnly);
        }

        return path;
    }
}
