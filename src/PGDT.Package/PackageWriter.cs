using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using PGDT.Core.Modeling;

namespace PGDT.Package;

/// <summary>
/// Writes a Package. The same content gives the same bytes, on Windows and on Linux: entries are sorted, and nothing
/// says when or where they were written.
/// </summary>
public static class PackageWriter
{
    // The first date that the format of zip files knows.
    private static readonly DateTimeOffset Epoch = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The version of PGDT, without the commit.</summary>
    public static string ToolVersion { get; } =
        typeof(PackageWriter).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    /// <summary>Writes a Package.</summary>
    public static byte[] Write(PackageContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var entries = new SortedDictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            [PackageEntries.Model] = ModelJson.Serialize(content.Model),
            [PackageEntries.References] = ToJson(new PackageReferences
            {
                References = [.. content.References.OrderBy(reference => reference.Kind).ThenBy(reference => reference.Name, StringComparer.Ordinal)],
            }),

            // Renames arrive with step 18. The entry is already there, so that every reader finds it.
            [PackageEntries.Refactorlog] = "{\n  \"formatVersion\": 1,\n  \"operations\": []\n}\n"u8.ToArray(),
        };
        AddFiles(PackageEntries.Scripts, content.Scripts);
        var manifest = new PackageManifest
        {
            FormatVersion = PackageManifest.CurrentFormatVersion,
            Name = content.Name,
            Version = content.Version,
            PostgresVersion = content.PostgresVersion,
            ToolVersion = ToolVersion,
            ServerVersion = content.ServerVersion,
            SearchPath = content.SearchPath,
            PreDeploymentScripts = AddFiles(PackageEntries.PreDeployment, content.PreDeploymentScripts),
            PostDeploymentScripts = AddFiles(PackageEntries.PostDeployment, content.PostDeploymentScripts),
            Hashes = entries.ToImmutableSortedDictionary(
                entry => entry.Key, entry => Convert.ToHexStringLower(SHA256.HashData(entry.Value.Span)), StringComparer.Ordinal),
        };
        entries.Add(PackageEntries.Manifest, ToJson(manifest));

        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in entries)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = Epoch;
                entry.ExternalAttributes = 0;
                using var target = entry.Open();
                target.Write(bytes.Span);
            }
        }

        var result = stream.ToArray();
        ForgetPlatform(result);
        return result;

        ImmutableArray<string> AddFiles(string folder, ImmutableArray<PackageFile> files)
        {
            var names = ImmutableArray.CreateBuilder<string>(files.Length);
            foreach (var file in files)
            {
                // Another file can already have this place: ../a.sql and _parent/a.sql.
                var place = PackageEntries.Of(folder, file.Path);
                var name = place;
                for (var number = 2; !entries.TryAdd(name, file.Content); number++)
                {
                    name = $"{place}~{number}{Path.GetExtension(place)}";
                }

                names.Add(name);
            }

            return names.MoveToImmutable();
        }
    }

    private static byte[] ToJson<T>(T value) =>
        [.. JsonSerializer.SerializeToUtf8Bytes(value, typeof(T), PackageJson.Canonical), (byte)'\n'];

    /// <summary>
    /// .NET writes the operating system in the directory at the end of the file. Say MS-DOS everywhere, as Windows does.
    /// </summary>
    private static void ForgetPlatform(Span<byte> archive)
    {
        const int EndLength = 22;
        const int HeaderLength = 46;

        // There is no comment, so the end record is at a fixed place.
        var end = archive[^EndLength..];
        var count = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
        var position = (int)BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
        for (var index = 0; index < count; index++)
        {
            var header = archive[position..];
            header[5] = 0;
            position += HeaderLength
                + BinaryPrimitives.ReadUInt16LittleEndian(header[28..])
                + BinaryPrimitives.ReadUInt16LittleEndian(header[30..])
                + BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
        }
    }
}
