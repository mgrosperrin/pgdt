using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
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

    private readonly string _directory;
    private readonly ImmutableArray<ManifestReference> _references;

    private BuildManifest(string directory, string output, ProjectOptions options, ImmutableArray<string> scripts, ImmutableArray<ManifestReference> references)
    {
        _directory = directory;
        OutputPath = Path.GetFullPath(ToSlash(output), directory);
        Options = options;
        Scripts = scripts;
        _references = references;
    }

    /// <summary>Where to write the result.</summary>
    public string OutputPath { get; }

    /// <summary>The settings of the project.</summary>
    public ProjectOptions Options { get; }

    /// <summary>The definition scripts, as Diagnostics show them, each one once.</summary>
    public ImmutableArray<string> Scripts { get; }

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
            Check(item.Kind is ManifestItemKind.Build, () => CompilationMessages.ManifestLater(JsonNamingPolicy.CamelCase.ConvertName(item.Kind.ToString()), $"items[{Text(index)}].kind"));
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

            Check(reference.Kind is ManifestReferenceKind.Extension,
                () => CompilationMessages.ManifestLater(JsonNamingPolicy.CamelCase.ConvertName(reference.Kind.ToString()), $"references[{Text(index)}].kind"));
            Check(reference.Name is { Length: > 0 } || reference.Path is { Length: > 0 },
                () => CompilationMessages.ManifestMissing($"references[{Text(index)}].name"));
        }

        if (!isValid)
        {
            return null;
        }

        var options = new ProjectOptions
        {
            PostgresVersion = properties.PostgresVersion,
            SearchPath = properties.SearchPath,
            Diagnostics = new()
            {
                TreatWarningsAsErrors = properties.TreatWarningsAsErrors,
                WarningsAsErrors = [.. properties.WarningsAsErrors],
                NoWarn = [.. properties.NoWarn],
            },
        };
        var directory = Path.GetFullPath(ToSlash(content.ProjectDirectory), Path.GetDirectoryName(fullPath)!);

        // MSBuild items can name a file twice, in a pattern and alone. That is not two definitions. Diagnostics show the
        // shortest path, whatever the order.
        var scripts = content.Items.Select(item => ToSlash(item.Path))
            .GroupBy(item => Path.GetFullPath(item, directory), OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .Select(file => file.OrderBy(item => item.Length).ThenBy(item => item, StringComparer.Ordinal).First())
            .ToImmutableArray();
        return new(directory, content.Output, options, scripts, content.References);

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

        void Report(Message reason) => diagnostics.Add(new(InvalidManifest, Start(path), CompilationMessages.PGDT0003(reason)));

        static string Text(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Reads the scripts and the Catalog packs. What cannot be read is reported and left out.</summary>
    public ProjectCompilation Load(ElementKindRegistry kinds, DiagnosticBag diagnostics, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        var texts = new SourceText?[Scripts.Length];
        Parallel.For(0, Scripts.Length, new ParallelOptions { CancellationToken = cancellationToken }, index =>
            SourceFile.TryRead(Path.GetFullPath(Scripts[index], _directory), Scripts[index], out texts[index], diagnostics));
        return ProjectCompilation.Create(kinds, Options, _references.Select(reference => FindPack(reference, diagnostics)).OfType<ReferencedExtension>())
            .WithAddedFiles(Scripts.Zip(texts).Where(file => file.Second is not null).Select(file => KeyValuePair.Create(file.First, file.Second!)));
    }

    private ReferencedExtension? FindPack(ManifestReference reference, DiagnosticBag diagnostics)
    {
        if (string.IsNullOrEmpty(reference.Path))
        {
            var name = reference.Name!;
            var extension = ReferencedExtension.BuiltIn(Options.PostgresVersion, name);
            if (extension is null)
            {
                diagnostics.Add(new(NoBuiltInPack, null, CompilationMessages.PGDT3007(name, Options.PostgresVersion)));
            }

            return extension;
        }

        var path = ToSlash(reference.Path);
        if (!SourceFile.TryReadBytes(Path.GetFullPath(path, _directory), path, out var bytes, diagnostics))
        {
            return null;
        }

        try
        {
            var extension = ReferencedExtension.Read(bytes);
            if (extension.Info.PostgresVersion == Options.PostgresVersion)
            {
                return extension;
            }

            diagnostics.Add(new(PackOfOtherVersion, Start(path),
                CompilationMessages.PGDT3006(extension.Name, extension.Info.PostgresVersion, Options.PostgresVersion)));
        }
        catch (JsonException)
        {
            diagnostics.Add(new(InvalidPack, Start(path), CompilationMessages.PGDT3005()));
        }

        return null;
    }

    // MSBuild writes what the project file has, often with the separator of Windows.
    private static string ToSlash(string path) => path.Replace('\\', '/');

    private static SourceLocation Start(string path) => SourceLocation.Create(path, SourceText.From(""), new(0, 0));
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
    Project,
    Package,
}

/// <summary>What a reference does with the elements of the other project.</summary>
internal enum ManifestReferenceMode
{
    External,
    Merge,
}

internal sealed record ManifestContent
{
    public required int SchemaVersion { get; init; }

    public string ProjectDirectory { get; init; } = "";

    public required string Output { get; init; }

    public ManifestProperties Properties { get; init; } = new();

    public ImmutableArray<ManifestItem> Items { get; init => field = value.IsDefault ? [] : value; } = [];

    public ImmutableArray<ManifestReference> References { get; init => field = value.IsDefault ? [] : value; } = [];
}

internal sealed record ManifestProperties
{
    public int PostgresVersion { get; init; } = new ProjectOptions().PostgresVersion;

    public ImmutableArray<string> SearchPath { get; init => field = value.IsDefault ? [] : value; } = new ProjectOptions().SearchPath;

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

    public ManifestReferenceMode Mode { get; init; }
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
