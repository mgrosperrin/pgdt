namespace PGDT.LanguageServer;

/// <summary>Paths and the URIs that editors use for them.</summary>
internal static class FilePath
{
    /// <summary>Compares paths as the disk does. macOS and Windows ignore the case.</summary>
    public static StringComparer Comparer { get; } = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The path of a file, or <see langword="null"/> for a document that is not one.</summary>
    public static string? FromUri(string? uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsFile)
        {
            return null;
        }

        // VS Code writes file:///c%3A/x, where .NET sees a folder named c:.
        var path = Uri.UnescapeDataString(parsed.AbsolutePath);
        return Path.GetFullPath(OperatingSystem.IsWindows() && path is ['/', _, ':', ..] ? path[1..] : parsed.Host.Length > 0 ? $"//{parsed.Host}{path}" : path);
    }

    /// <summary>The URI of a file.</summary>
    public static string ToUri(string path)
    {
        var parts = path.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString);
        return (path.StartsWith(@"\\", StringComparison.Ordinal) ? "file:" : path.StartsWith('/') ? "file://" : "file:///") + string.Join('/', parts);
    }
}
