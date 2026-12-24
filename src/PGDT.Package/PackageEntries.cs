namespace PGDT.Package;

/// <summary>The names of the entries of a Package.</summary>
internal static class PackageEntries
{
    public const string Manifest = "manifest.json";
    public const string Model = "model.json";
    public const string References = "references.json";
    public const string Refactorlog = "refactorlog.json";
    public const string Scripts = "scripts/";
    public const string PreDeployment = "predeploy/";
    public const string PostDeployment = "postdeploy/";

    /// <summary>
    /// The name of the entry of a file. A project can have files outside its folder; an entry never has a path that
    /// leaves the place where someone extracts the Package, nor characters that are special on Windows.
    /// </summary>
    public static string Of(string folder, string path)
    {
        var parts = path.Split('/').Where(part => part is not ("" or ".")).Select(part => part switch
        {
            ".." => "_parent",
            [var drive, ':'] when char.IsAsciiLetter(drive) => drive.ToString(),
            _ => part.Replace(':', '_').Replace('\\', '_'),
        });
        return folder + string.Join('/', parts);
    }

    /// <summary>Whether an entry has a name that <see cref="Of"/> can give.</summary>
    public static bool IsSafe(string name) =>
        name.AsSpan().IndexOfAny(':', '\\', '\0') < 0 && !name.Split('/').Any(part => part is "" or "." or "..");
}
