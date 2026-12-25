using System.Collections.Immutable;
using PGDT.Core.Modeling;
using PGDT.Core.Refactoring;

namespace PGDT.Package;

/// <summary>A file in a Package.</summary>
/// <param name="Path">Relative to its project, with <c>/</c>.</param>
/// <param name="Content">Its bytes, as they are on the disk.</param>
public sealed record PackageFile(string Path, ReadOnlyMemory<byte> Content);

/// <summary>What a project depends on.</summary>
public enum PackageReferenceKind
{
    /// <summary>An extension of PostgreSQL.</summary>
    Extension,

    /// <summary>Another Package, from a project, a file or a NuGet package.</summary>
    Package,
}

/// <summary>What a project does with the elements of a Package that it references.</summary>
public enum PackageReferenceMode
{
    /// <summary>They can be used, and are deployed by their own Package.</summary>
    External,

    /// <summary>They become part of the project, which deploys them.</summary>
    Merge,
}

/// <summary>A dependency of a Package.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Name">The name of the extension or of the Package.</param>
/// <param name="Version">Its version, when it is known.</param>
/// <param name="Mode">What the project does with it; an extension is always external.</param>
/// <param name="NuGetId">The id of the NuGet package that has it, when it comes from one.</param>
/// <param name="RequiredBy">
/// The Package that references it, when the project itself does not: only for people, because the project cannot use it.
/// </param>
public sealed record PackageReference(
    PackageReferenceKind Kind, string Name, string? Version = null, PackageReferenceMode Mode = PackageReferenceMode.External,
    string? NuGetId = null, string? RequiredBy = null);

/// <summary>What to put in a Package.</summary>
public sealed record PackageContent
{
    /// <summary>The name of the Package. Other projects report it with the elements that it provides.</summary>
    public required string Name { get; init; }

    /// <summary>The version that its author gives to it.</summary>
    public required string Version { get; init; }

    /// <summary>The PostgreSQL major version that it is for.</summary>
    public required int PostgresVersion { get; init; }

    /// <summary>The full version of the server, when the Model comes from a database.</summary>
    public string? ServerVersion { get; init; }

    /// <summary>The search path that gave its Model.</summary>
    public required ImmutableArray<string> SearchPath { get; init; }

    /// <summary>The structure. Elements that a reference provides have a <see cref="Element.Provider"/>.</summary>
    public required Model Model { get; init; }

    /// <summary>The definition scripts, for people and tools that read the Package. The Model does not need them.</summary>
    public ImmutableArray<PackageFile> Scripts { get; init; } = [];

    /// <summary>What to run before the deployment, in order.</summary>
    public ImmutableArray<PackageFile> PreDeploymentScripts { get; init; } = [];

    /// <summary>What to run after the deployment, in order.</summary>
    public ImmutableArray<PackageFile> PostDeploymentScripts { get; init; } = [];

    /// <summary>The names that the elements had.</summary>
    public Refactorlog Refactorlog { get; init; } = Refactorlog.Empty;

    /// <summary>The dependencies.</summary>
    public ImmutableArray<PackageReference> References { get; init; } = [];
}
