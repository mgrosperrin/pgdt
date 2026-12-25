using System.Collections.Immutable;
using PGDT.Core.Refactoring;
using PGDT.Package;

namespace PGDT.Compilation;

/// <summary>Everything that a <see cref="BuildManifest"/> names, read once: what is compiled is what is packed.</summary>
public sealed class LoadedProject
{
    private readonly BuildManifest _manifest;

    internal LoadedProject(BuildManifest manifest, ProjectCompilation compilation)
    {
        _manifest = manifest;
        Compilation = compilation;
    }

    /// <summary>The definition scripts and the references.</summary>
    public ProjectCompilation Compilation { get; }

    internal ImmutableArray<PackageFile> Scripts { get; init; } = [];

    /// <summary>What runs before a deployment.</summary>
    public ImmutableArray<PackageFile> PreDeploymentScripts { get; internal init; } = [];

    /// <summary>What runs after a deployment.</summary>
    public ImmutableArray<PackageFile> PostDeploymentScripts { get; internal init; } = [];

    /// <summary>The Packages and the extensions that the project needs.</summary>
    public ImmutableArray<PackageReference> References { get; internal init; } = [];

    /// <summary>The names that the elements had, from all the files of the project.</summary>
    public Refactorlog Refactorlog { get; internal init; } = Refactorlog.Empty;

    /// <summary>What to put in the Package.</summary>
    /// <param name="result">Of <see cref="Compilation"/>, without errors.</param>
    public PackageContent ToPackage(CompilationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new()
        {
            Name = _manifest.Name,
            Version = _manifest.Version,
            PostgresVersion = _manifest.Options.PostgresVersion,
            SearchPath = _manifest.Options.SearchPath,
            Model = result.Model,
            Scripts = Scripts,
            PreDeploymentScripts = PreDeploymentScripts,
            PostDeploymentScripts = PostDeploymentScripts,
            References = References,
            Refactorlog = Refactorlog,
        };
    }
}
