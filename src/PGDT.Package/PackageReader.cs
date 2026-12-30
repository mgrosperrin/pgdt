using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Refactoring;

namespace PGDT.Package;

/// <summary>A file is not a Package that this version of PGDT can read.</summary>
/// <param name="reason">What to tell the user.</param>
/// <param name="innerException">What failed.</param>
public sealed class InvalidPackageException(Message reason, Exception? innerException = null) : Exception(reason?.Id, innerException)
{
    /// <summary>What to tell the user.</summary>
    public Message Reason { get; } = reason!;
}

/// <summary>Reads a Package. The manifest is read first, and each other part when it is asked for.</summary>
/// <remarks>
/// A Package can come from anywhere: nothing in it is trusted. What the reader gives has the hash that the manifest
/// says, a size that fits in memory, and paths that stay in the folder where someone extracts them.
/// </remarks>
public sealed class PackageReader : IDisposable
{
    /// <summary>The greatest size of an entry, in bytes. The Model of thousands of tables is a hundred times smaller.</summary>
    internal const int MaximumEntrySize = 1 << 29;

    private readonly ZipArchive _archive;

    private PackageReader(ZipArchive archive)
    {
        _archive = archive;
        Manifest = Guard(() =>
        {
            // Before anything else, because the rest can have another shape.
            var bytes = Extract(PackageEntries.Manifest);
            var version = (JsonSerializer.Deserialize(bytes, PackageFormatJson.Default.PackageFormat) ?? throw new JsonException()).FormatVersion;
            if (version > PackageManifest.CurrentFormatVersion)
            {
                throw new InvalidPackageException(PackageMessages.PackageNewer(version, PackageManifest.CurrentFormatVersion));
            }

            var manifest = (PackageManifest)JsonSerializer.Deserialize(bytes, typeof(PackageManifest), PackageJson.Canonical)!;
            return manifest.Name.Length > 0 && !manifest.Name.Any(char.IsControl) ? manifest : throw new InvalidDataException(nameof(manifest.Name));
        });
    }

    /// <summary>What the Package says about itself.</summary>
    public PackageManifest Manifest { get; }

    /// <summary>Opens a Package.</summary>
    /// <param name="stream">Its bytes, in a stream that can seek. The reader closes it.</param>
    /// <exception cref="InvalidPackageException">It is not a Package, or a newer version of PGDT made it.</exception>
    public static PackageReader Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ZipArchive? archive = null;
        try
        {
            archive = Guard(() => new ZipArchive(stream, ZipArchiveMode.Read));
            return new(archive);
        }
        catch
        {
            archive?.Dispose();
            stream.Dispose();
            throw;
        }
    }

    /// <summary>The structure.</summary>
    /// <exception cref="InvalidPackageException">The Package is damaged.</exception>
    public Model ReadModel() => Guard(() => ModelJson.Deserialize(ReadEntry(PackageEntries.Model)));

    /// <summary>The names that the elements had.</summary>
    /// <param name="diagnostics">Where to report the operations that this version of PGDT does not know.</param>
    /// <exception cref="InvalidPackageException">The Package is damaged.</exception>
    public Refactorlog ReadRefactorlog(DiagnosticBag diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        return Guard(() =>
        {
            var problems = new DiagnosticBag();
            var log = Refactorlog.Read(ReadEntry(PackageEntries.Refactorlog), PackageEntries.Refactorlog, problems) ?? throw new InvalidDataException(PackageEntries.Refactorlog);
            diagnostics.AddRange(problems.ToImmutable());
            return log;
        });
    }

    /// <summary>The dependencies.</summary>
    /// <exception cref="InvalidPackageException">The Package is damaged.</exception>
    public ImmutableArray<PackageReference> ReadReferences() => Guard(() =>
        JsonSerializer.Deserialize(ReadEntry(PackageEntries.References), typeof(PackageReferences), PackageJson.Canonical)
            is PackageReferences { References: { IsDefault: false } references } && references.All(reference => reference is not null)
            ? references
            : throw new JsonException());

    /// <summary>The definition scripts, sorted.</summary>
    /// <exception cref="InvalidPackageException">The Package is damaged.</exception>
    public ImmutableArray<PackageFile> ReadScripts() => ReadFiles(
        PackageEntries.Scripts, Manifest.Hashes.Keys.Where(name => name.StartsWith(PackageEntries.Scripts, StringComparison.Ordinal)));

    /// <summary>What to run before the deployment, in order.</summary>
    /// <exception cref="InvalidPackageException">The Package is damaged.</exception>
    public ImmutableArray<PackageFile> ReadPreDeploymentScripts() => ReadFiles(PackageEntries.PreDeployment, Manifest.PreDeploymentScripts);

    /// <summary>What to run after the deployment, in order.</summary>
    /// <exception cref="InvalidPackageException">The Package is damaged.</exception>
    public ImmutableArray<PackageFile> ReadPostDeploymentScripts() => ReadFiles(PackageEntries.PostDeployment, Manifest.PostDeploymentScripts);

    /// <inheritdoc />
    public void Dispose() => _archive.Dispose();

    private ImmutableArray<PackageFile> ReadFiles(string folder, IEnumerable<string> names) => Guard(() => names
        .Select(name => name is not null && name.StartsWith(folder, StringComparison.Ordinal) && PackageEntries.IsSafe(name)
            ? new PackageFile(name[folder.Length..], ReadEntry(name))
            : throw new InvalidDataException(name))
        .ToImmutableArray());

    private byte[] ReadEntry(string name)
    {
        var bytes = Extract(name);
        return Manifest.Hashes[name] == Convert.ToHexStringLower(SHA256.HashData(bytes)) ? bytes : throw new InvalidDataException(name);
    }

    private byte[] Extract(string name)
    {
        var entry = _archive.GetEntry(name) ?? throw new InvalidDataException(name);
        if (entry.Length > MaximumEntrySize)
        {
            throw new InvalidDataException(name);
        }

        // The size is what the archive says: do not read more, and do not accept less.
        using var source = entry.Open();
        var bytes = new byte[entry.Length];
        source.ReadExactly(bytes);
        return source.ReadByte() < 0 ? bytes : throw new InvalidDataException(name);
    }

    /// <summary>Everything that can go wrong with bytes that someone else wrote means the same thing for the user.</summary>
    private static T Guard<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or FormatException or KeyNotFoundException
            or InvalidOperationException or ArgumentException or OverflowException or EndOfStreamException or NotSupportedException)
        {
            throw new InvalidPackageException(PackageMessages.PackageDamaged(), exception);
        }
    }
}

internal sealed record PackageFormat
{
    public required int FormatVersion { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PackageFormat))]
[SuppressMessage("ApiDesign", "RS0030", Justification = "The other part of the class comes from the generator of System.Text.Json.")]
internal sealed partial class PackageFormatJson : JsonSerializerContext;
