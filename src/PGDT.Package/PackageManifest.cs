using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PGDT.Package;

/// <summary>What a Package says about itself: <c>manifest.json</c>. Its format is public: <c>docs/user/reference/package-format.md</c>.</summary>
public sealed record PackageManifest
{
    /// <summary>The version of the format of the whole Package. It changes when an older reader would be wrong.</summary>
    public const int CurrentFormatVersion = 1;

    /// <summary>The version of the format of this Package.</summary>
    public required int FormatVersion { get; init; }

    /// <summary>The name of the Package.</summary>
    public required string Name { get; init; }

    /// <summary>The version that its author gives to it.</summary>
    public required string Version { get; init; }

    /// <summary>The PostgreSQL major version that it is for.</summary>
    public required int PostgresVersion { get; init; }

    /// <summary>The full version of the server, when the Model comes from a database.</summary>
    public string? ServerVersion { get; init; }

    /// <summary>The version of PGDT that made it.</summary>
    public required string ToolVersion { get; init; }

    /// <summary>The search path that gave its Model.</summary>
    public required ImmutableArray<string> SearchPath { get; init; }

    /// <summary>The entries to run before the deployment, in order.</summary>
    public ImmutableArray<string> PreDeploymentScripts { get; init => field = value.IsDefault ? [] : value; } = [];

    /// <summary>The entries to run after the deployment, in order.</summary>
    public ImmutableArray<string> PostDeploymentScripts { get; init => field = value.IsDefault ? [] : value; } = [];

    /// <summary>The SHA-256 of every other entry, in hexadecimal. Two Packages with the same ones say the same thing.</summary>
    public required ImmutableSortedDictionary<string, string> Hashes { get; init => field = value.WithComparers(StringComparer.Ordinal); }
}

internal sealed record PackageReferences
{
    public required ImmutableArray<PackageReference> References { get; init; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(PackageManifest))]
[JsonSerializable(typeof(PackageReferences))]
[SuppressMessage("ApiDesign", "RS0030", Justification = "The other part of the class comes from the generator of System.Text.Json.")]
internal sealed partial class PackageJson : JsonSerializerContext
{
    /// <summary>The one way to write JSON in a Package: the same content always gives the same bytes.</summary>
    public static PackageJson Canonical => field ??= new(new JsonSerializerOptions(Default.Options)
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters =
        {
            new JsonStringEnumConverter<PackageReferenceKind>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<PackageReferenceMode>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
        },
    });
}
