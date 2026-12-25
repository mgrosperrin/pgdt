using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace PGDT.Build;

/// <summary>Finds the Packages in the NuGet packages that a project references.</summary>
public sealed class FindReferencedPackages : Microsoft.Build.Utilities.Task
{
    /// <summary>Creates the task.</summary>
    public FindReferencedPackages()
        : base(BuildStrings.Resources)
    {
    }

    /// <summary>What the project references, with the metadata <c>Mode</c>: External when it is empty.</summary>
    public ITaskItem[] References { get; set; } = [];

    /// <summary>The Packages in restored NuGet packages, with the metadata <c>NuGetPackageId</c>.</summary>
    public ITaskItem[] Files { get; set; } = [];

    /// <summary>Those of the packages that the project itself references.</summary>
    [Output]
    public ITaskItem[] Packages { get; private set; } = [];

    /// <inheritdoc />
    public override bool Execute()
    {
        // A package of a package can be there too, when someone changed what NuGet hides by default.
        Packages =
        [
            .. from reference in References
               from file in Files
               where file.GetMetadata("NuGetPackageId").Equals(reference.ItemSpec, StringComparison.OrdinalIgnoreCase)
               select new TaskItem(System.IO.Path.GetFullPath(file.ItemSpec), new Dictionary<string, string>
               {
                   ["Mode"] = reference.GetMetadata("Mode") is { Length: > 0 } mode ? mode : "External",
                   ["From"] = "nuget",
                   ["NuGetPackageId"] = reference.ItemSpec,
               }),
        ];

        // Someone wants something of a package that has nothing, or that NuGet replaced by a project.
        foreach (var reference in References.Where(reference => reference.GetMetadata("Mode").Length > 0 && !Packages.Any(package => package.GetMetadata("NuGetPackageId") == reference.ItemSpec)))
        {
            Log.LogErrorWithCodeFromResources(BuildStrings.NoPackage, reference.ItemSpec);
        }

        return !Log.HasLoggedErrors;
    }
}
