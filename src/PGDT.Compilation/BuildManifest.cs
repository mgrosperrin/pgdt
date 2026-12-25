using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Options;
using PGDT.Core.Refactoring;
using PGDT.Package;
using PGDT.Text;

namespace PGDT.Compilation;

/// <summary>
/// What a build asks the compiler to do: a JSON file that MSBuild writes, described in <c>docs/agents/compiler.md</c>.
/// </summary>
public sealed class BuildManifest
{
    /// <summary>The version of the format. It changes when a reader of the previous version would be wrong.</summary>
    public const int SchemaVersion = 1;

    /// <summary>PGDT0003: the manifest is wrong.</summary>
    public static readonly DiagnosticDescriptor InvalidManifest = new("PGDT0003", DiagnosticSeverity.Error);

    /// <summary>PGDT3005: a file is not a Catalog pack.</summary>
    public static readonly DiagnosticDescriptor InvalidPack = new("PGDT3005", DiagnosticSeverity.Error);

    /// <summary>PGDT3006: a Catalog pack is for another version of PostgreSQL.</summary>
    public static readonly DiagnosticDescriptor PackOfOtherVersion = new("PGDT3006", DiagnosticSeverity.Error);

    /// <summary>PGDT3007: a reference to an extension that PGDT does not know.</summary>
    public static readonly DiagnosticDescriptor NoBuiltInPack = new("PGDT3007", DiagnosticSeverity.Error);

    private readonly ImmutableArray<ManifestItem> _items;
    private readonly ImmutableArray<ManifestReference> _references;

    private BuildManifest(string directory, ManifestContent content, ProjectOptions options)
    {
        Directory = directory;
        _items = OnePerFile(content.Items, directory);
        _references = [.. content.References.Select(reference => reference with { Path = reference.Path is null ? null : ToSlash(reference.Path) })];
        OutputPath = Path.GetFullPath(ToSlash(content.Output), directory);
        Name = content.Name ?? Path.GetFileNameWithoutExtension(OutputPath);
        Version = content.Version;
        Options = options;
    }

    /// <summary>The name of the Package.</summary>
    public string Name { get; }

    /// <summary>The version of the Package.</summary>
    public string Version { get; }

    /// <summary>Where to write the result.</summary>
    public string OutputPath { get; }

    /// <summary>Where the project is: relative paths start there.</summary>
    public string Directory { get; }

    /// <summary>The files that remember the names that things had.</summary>
    public ImmutableArray<string> RefactorlogPaths => [.. _items.Where(item => item.Kind == ManifestItemKind.Refactorlog).Select(item => item.Path)];

    /// <summary>The definition scripts, as Diagnostics show them. They start in <see cref="Directory"/>.</summary>
    public ImmutableArray<string> ScriptPaths => [.. _items.Where(item => item.Kind == ManifestItemKind.Build).Select(item => item.Path)];

    /// <summary>The complete paths of the Packages that the project references.</summary>
    public ImmutableArray<string> PackagePaths => [.. _references.Where(reference => reference.Kind == ManifestReferenceKind.Package).Select(reference => Path.GetFullPath(reference.Path!, Directory)).Distinct()];

    /// <summary>The settings of the project.</summary>
    public ProjectOptions Options { get; }

    /// <summary>The same text for two ways to write the path of one file.</summary>
    internal static string Identify(string path, string directory) =>
        OperatingSystem.IsWindows() ? Path.GetFullPath(path, directory).ToUpperInvariant() : Path.GetFullPath(path, directory);

    /// <summary>Reads a manifest.</summary>
    /// <param name="fullPath">Where it is.</param>
    /// <param name="path">What Diagnostics show.</param>
    /// <param name="diagnostics">Where to report what is wrong with it.</param>
    /// <returns><see langword="null"/> when it cannot be used.</returns>
    public static BuildManifest? Read(string fullPath, string path, DiagnosticBag diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        if (!SourceFile.TryReadBytes(fullPath, path, out var bytes, diagnostics))
        {
            return null;
        }

        ManifestContent content;
        try
        {
            // Without the byte order mark that some writers add.
            var json = bytes is [0xEF, 0xBB, 0xBF, ..] ? bytes.AsSpan(3) : bytes;
            content = JsonSerializer.Deserialize(json, ManifestJson.Default.ManifestContent)
                ?? throw new JsonException(null, "$", 0, 0);
        }
        catch (JsonException exception)
        {
            Report(CompilationMessages.ManifestJson(exception.Path ?? "$", (exception.LineNumber ?? 0) + 1));
            return null;
        }

        var isValid = true;
        Check(content.SchemaVersion == SchemaVersion, () => CompilationMessages.ManifestVersion(content.SchemaVersion, SchemaVersion));
        CheckPath(content.Output, "output");
        Check(content.Name is not "", () => CompilationMessages.ManifestMissing("name"));
        Check(content.Version.Length > 0, () => CompilationMessages.ManifestMissing("version"));
        Check(!content.ProjectDirectory.Contains('\0', StringComparison.Ordinal), () => CompilationMessages.ManifestValue("projectDirectory", "NUL"));
        var properties = content.Properties;
        Check(
            properties.PostgresVersion is >= ProjectOptions.MinimumPostgresVersion and <= ProjectOptions.MaximumPostgresVersion,
            () => CompilationMessages.ManifestValue("properties.postgresVersion", Text(properties.PostgresVersion)));
        Check(
            properties.SearchPath.Any(schema => schema != CatalogPack.SystemSchema) && properties.SearchPath.All(schema => schema is { Length: > 0 }),
            () => CompilationMessages.ManifestValue("properties.searchPath", string.Join(", ", properties.SearchPath.Select(schema => schema ?? "null"))));
        foreach (var (item, index) in content.Items.Select((item, index) => (item, index)))
        {
            if (item is null)
            {
                Check(false, () => CompilationMessages.ManifestValue($"items[{Text(index)}]", "null"));
                continue;
            }

            CheckPath(item.Path, $"items[{Text(index)}].path");
        }

        foreach (var (reference, index) in content.References.Select((reference, index) => (reference, index)))
        {
            if (reference is null)
            {
                Check(false, () => CompilationMessages.ManifestValue($"references[{Text(index)}]", "null"));
                continue;
            }

            if (reference.Path is { Length: > 0 })
            {
                CheckPath(reference.Path, $"references[{Text(index)}].path");
            }

            var hasName = reference.Kind is ManifestReferenceKind.Extension or ManifestReferenceKind.Role;
            Check((reference.Path is { Length: > 0 } && reference.Kind != ManifestReferenceKind.Role) || (hasName && reference.Name is { Length: > 0 }),
                () => CompilationMessages.ManifestMissing($"references[{Text(index)}].{(hasName ? "name" : "path")}"));
        }

        if (!isValid)
        {
            return null;
        }

        var options = new ProjectOptions
        {
            PostgresVersion = properties.PostgresVersion,
            SearchPath = properties.SearchPath,
            CheckPlpgsqlBodies = properties.CheckPlpgsqlBodies,
            Roles = [.. content.References.Where(reference => reference.Kind == ManifestReferenceKind.Role).Select(reference => reference.Name!)],
            Diagnostics = new()
            {
                TreatWarningsAsErrors = properties.TreatWarningsAsErrors,
                WarningsAsErrors = [.. properties.WarningsAsErrors],
                NoWarn = [.. properties.NoWarn],
            },
        };
        return new(Path.GetFullPath(ToSlash(content.ProjectDirectory), Path.GetDirectoryName(fullPath)!), content, options);

        void CheckPath(string value, string member)
        {
            Check(value.Length > 0, () => CompilationMessages.ManifestMissing(member));
            Check(!value.Contains('\0', StringComparison.Ordinal), () => CompilationMessages.ManifestValue(member, "NUL"));
        }

        void Check(bool condition, Func<Message> message)
        {
            if (!condition)
            {
                isValid = false;
                Report(message());
            }
        }

        void Report(Message reason) => diagnostics.Add(new(InvalidManifest, SourceFile.Start(path), CompilationMessages.PGDT0003(reason)));

        static string Text(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Reads the files and the references. What cannot be read is reported and left out.</summary>
    public LoadedProject Load(ElementKindRegistry kinds, DiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
        Load(kinds, diagnostics, null, null, cancellationToken);

    /// <summary>Reads the files and the references, for someone who is about to write one of them.</summary>
    /// <param name="kinds">The kinds of elements.</param>
    /// <param name="diagnostics">Where to report what cannot be read.</param>
    /// <param name="newFile">The complete path of a file that can be missing.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public LoadedProject Load(ElementKindRegistry kinds, DiagnosticBag diagnostics, string? newFile, CancellationToken cancellationToken = default) =>
        Load(kinds, diagnostics, newFile, null, cancellationToken);

    /// <summary>Reads the files and the references, for an editor that has a newer version of some Packages.</summary>
    /// <param name="kinds">The kinds of elements.</param>
    /// <param name="diagnostics">Where to report what cannot be read.</param>
    /// <param name="findPackage">Gives the content of a Package by its complete path, or nothing to read the disk.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public LoadedProject Load(ElementKindRegistry kinds, DiagnosticBag diagnostics, Func<string, byte[]?> findPackage, CancellationToken cancellationToken = default) =>
        Load(kinds, diagnostics, null, findPackage, cancellationToken);

    private LoadedProject Load(ElementKindRegistry kinds, DiagnosticBag diagnostics, string? newFile, Func<string, byte[]?>? findPackage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        var files = new (SourceText? Text, PackageFile? File)[_items.Length];
        Parallel.For(0, _items.Length, new ParallelOptions { CancellationToken = cancellationToken }, index =>
        {
            var path = _items[index].Path;
            var fullPath = Path.GetFullPath(path, Directory);
            if (fullPath == newFile && !File.Exists(newFile))
            {
                return;
            }

            if (SourceFile.TryRead(fullPath, path, out var text, out var bytes, diagnostics))
            {
                files[index] = (text, new(path, bytes));
            }
        });

        var references = new ReferenceLoader(this, Directory, kinds, diagnostics, findPackage);
        references.Load(_references);
        var scripts = _items.Zip(files).Where(item => item.First.Kind == ManifestItemKind.Build && item.Second.Text is not null)
            .Select(item => KeyValuePair.Create(item.First.Path, item.Second.Text!));
        return new(this, ProjectCompilation.Create(kinds, Options, references.Extensions, references.Packages).WithAddedFiles(scripts))
        {
            Scripts = FilesOf(ManifestItemKind.Build),
            PreDeploymentScripts = FilesOf(ManifestItemKind.PreDeploy),
            PostDeploymentScripts = FilesOf(ManifestItemKind.PostDeploy),
            References = references.References,
            Refactorlog = ReadLogs(),
        };

        ImmutableArray<PackageFile> FilesOf(ManifestItemKind kind) =>
            [.. _items.Zip(files).Where(item => item.First.Kind == kind).Select(item => item.Second.File).OfType<PackageFile>()];

        Refactorlog ReadLogs()
        {
            var log = Refactorlog.Merge(FilesOf(ManifestItemKind.Refactorlog).Select(file => Refactorlog.Read(file.Content, file.Path, diagnostics)).OfType<Refactorlog>());
            diagnostics.AddRange(log.FindUnknownKinds(kinds));

            // The project deploys the elements of a merged Package, so it renames them too.
            return Refactorlog.Merge([log, .. references.Refactorlogs]);
        }
    }

    /// <summary>
    /// MSBuild items can name a file twice, in a pattern and alone. That is not two definitions. Diagnostics show the
    /// shortest path, whatever the order. All paths are relative: a Package does not say where a project is on a disk.
    /// </summary>
    private static ImmutableArray<ManifestItem> OnePerFile(ImmutableArray<ManifestItem> items, string directory) =>
    [
        .. items.Select(item => item with
            {
                Path = ToSlash(Path.IsPathFullyQualified(item.Path) ? Path.GetRelativePath(directory, item.Path) : item.Path),
            })
            .GroupBy(item => (item.Kind, Path: Identify(item.Path, directory)))
            .Select(file => file.OrderBy(item => item.Path.Length).ThenBy(item => item.Path, StringComparer.Ordinal).First()),
    ];

    // MSBuild writes what the project file has, often with the separator of Windows.
    private static string ToSlash(string path) => path.Replace('\\', '/');

}

/// <summary>A sort of file of a project.</summary>
internal enum ManifestItemKind
{
    Build,
    PreDeploy,
    PostDeploy,
    Refactorlog,
}

/// <summary>A sort of reference of a project.</summary>
internal enum ManifestReferenceKind
{
    Extension,
    Package,
    Role,
}

internal sealed record ManifestContent
{
    public required int SchemaVersion { get; init; }

    public string ProjectDirectory { get; init; } = "";

    public required string Output { get; init; }

    public string? Name { get; init; }

    public string Version { get; init; } = "1.0.0";

    public ManifestProperties Properties { get; init; } = new();

    public ImmutableArray<ManifestItem> Items { get; init => field = value.IsDefault ? [] : value; } = [];

    public ImmutableArray<ManifestReference> References { get; init => field = value.IsDefault ? [] : value; } = [];
}

internal sealed record ManifestProperties
{
    public int PostgresVersion { get; init; } = new ProjectOptions().PostgresVersion;

    public ImmutableArray<string> SearchPath { get; init => field = value.IsDefault ? [] : value; } = new ProjectOptions().SearchPath;

    public bool CheckPlpgsqlBodies { get; init; } = new ProjectOptions().CheckPlpgsqlBodies;

    public bool TreatWarningsAsErrors { get; init; }

    public ImmutableArray<string> WarningsAsErrors { get; init => field = value.IsDefault ? [] : value; } = [];

    public ImmutableArray<string> NoWarn { get; init => field = value.IsDefault ? [] : value; } = [];
}

internal sealed record ManifestItem
{
    public required ManifestItemKind Kind { get; init; }

    public required string Path { get; init; }
}

internal sealed record ManifestReference
{
    public required ManifestReferenceKind Kind { get; init; }

    public string? Name { get; init; }

    public string? Path { get; init; }

    public string? Version { get; init; }

    public PackageReferenceMode Mode { get; init; }

    public string? NuGetId { get; init; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    RespectNullableAnnotations = true,
    AllowDuplicateProperties = false,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(ManifestContent))]
[SuppressMessage("ApiDesign", "RS0030", Justification = "The other part of the class comes from the generator of System.Text.Json.")]
internal sealed partial class ManifestJson : JsonSerializerContext;
