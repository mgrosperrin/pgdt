using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NJsonSchema;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.TestKit.ToyKinds;

namespace PGDT.Package.Tests;

[UnitTest]
public class PackageTests
{
    private static readonly PackageContent Content = new()
    {
        Name = "Shop",
        Version = "1.2.0-beta",
        PostgresVersion = 17,
        SearchPath = ["app", "public"],
        Model = ToyProject.Compile("CREATE TABLE app.\"Été\" (id serial, parent int REFERENCES app.\"Été\"); COMMENT ON TABLE app.\"Été\" IS '<a & b>'"),
        Scripts = [File("tables/b.sql", "-- b\r\n"), File("a é.sql", "-- a"), File("../shared/./c.sql", "-- c"), File("C:/d.sql", "-- d")],
        PreDeploymentScripts = [File("z.sql", "-- first"), File("a.sql", "-- second")],
        PostDeploymentScripts = [File("post/seed.sql", "-- seed")],
        References =
        [
            new(PackageReferenceKind.Package, "Shell", "2.0", PackageReferenceMode.Merge),
            new(PackageReferenceKind.Extension, "pg_trgm", "1.6"),
            new(PackageReferenceKind.Extension, "citext"),
        ],
        Refactorlog = Renames.Log(("table:app.a", "table:app.b"), ("table:app.b", "table:sales.b")),
    };

    [Fact]
    public void A_package_gives_back_what_was_written()
    {
        using var reader = Open(PackageWriter.Write(Content));

        reader.Manifest.Should().BeEquivalentTo(new { Content.Name, Content.Version, Content.PostgresVersion, PackageWriter.ToolVersion, FormatVersion = 1 });
        reader.Manifest.SearchPath.Should().Equal("app", "public");
        reader.ReadModel().Should().Be(Content.Model);
        reader.ReadModel().Elements.Select(element => element.Origin).Should().Equal(Content.Model.Elements.Select(element => element.Origin));
        Texts(reader.ReadScripts()).Should().Equal("C/d.sql: -- d", "_parent/shared/c.sql: -- c", "a é.sql: -- a", "tables/b.sql: -- b\r\n");
        Texts(reader.ReadPreDeploymentScripts()).Should().Equal("z.sql: -- first", "a.sql: -- second");
        Texts(reader.ReadPostDeploymentScripts()).Should().Equal("post/seed.sql: -- seed");
        reader.ReadReferences().Should().Equal(Content.References[2], Content.References[1], Content.References[0]);

        var problems = new DiagnosticBag();
        reader.ReadRefactorlog(problems).Operations.Should().Equal(Content.Refactorlog.Operations);
        problems.ToImmutable().Should().BeEmpty();

        static IEnumerable<string> Texts(IEnumerable<PackageFile> files) => files.Select(file => $"{file.Path}: {Encoding.UTF8.GetString(file.Content.Span)}");
    }

    [Fact]
    public void The_same_content_gives_the_same_bytes_on_every_machine()
    {
        var bytes = PackageWriter.Write(Content);

        PackageWriter.Write(Content with { Scripts = [.. Content.Scripts.Reverse()], References = [.. Content.References.Reverse()] }).Should().Equal(bytes);
        AmbientCulture.ForEach(() => Convert.ToHexString(PackageWriter.Write(Content))).Should().AllBe(Convert.ToHexString(bytes));

        // CI runs this on Windows and on Linux. The snapshot leaves out what a new version of PGDT or of .NET changes.
        using var archive = new ZipArchive(new MemoryStream(bytes));
        Snapshot.Text(string.Concat(archive.Entries.Select(entry =>
        {
            using var content = entry.Open();
            var text = new StreamReader(content).ReadToEnd();
            return entry.FullName == "manifest.json"
                ? $"{entry.FullName} {entry.LastWriteTime.DateTime:s}\n{text.Replace(PackageWriter.ToolVersion, "<version>", StringComparison.Ordinal)}"
                : $"{entry.FullName} {entry.LastWriteTime.DateTime:s} {Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))}\n";
        })));
        bytes.AsSpan().IndexOf("PK\x01\x02"u8).Should().BePositive();
        bytes[bytes.AsSpan().IndexOf("PK\x01\x02"u8) + 5].Should().Be(0, "the operating system is not in the file");
    }

    [Theory]
    [InlineData("manifest.json", "package-manifest")]
    [InlineData("references.json", "package-references")]
    [InlineData("model.json", "model")]
    public async Task The_published_schemas_describe_a_package(string entry, string schemaName)
    {
        var schema = await JsonSchema.FromFileAsync(
            Path.Combine(RepositoryRoot(), "docs", "schemas", $"{schemaName}.schema.json"), TestContext.Current.CancellationToken);
        using var archive = new ZipArchive(new MemoryStream(PackageWriter.Write(Everything())));
        using var reader = new StreamReader(archive.GetEntry(entry)!.Open());
        var json = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);

        schema.Validate(json).Should().BeEmpty();

        // The schema says something: it knows every member, and refuses another version.
        Undescribed(JToken.Parse(json), schema).Distinct().Should().BeEmpty();
        schema.Validate(json.Replace("\"formatVersion\": 1", "\"formatVersion\": 2", StringComparison.Ordinal).Replace("\"kind\"", "\"kin\"", StringComparison.Ordinal))
            .Should().NotBeEmpty();
    }

    [Fact]
    public void Every_file_has_its_place()
    {
        using var reader = Open(PackageWriter.Write(Content with
        {
            Scripts = [File("../a.sql", "1"), File("_parent/a.sql", "2"), File("C:/a.sql", "3"), File("a:b\\c.sql", "4"), File(":/..:/d.sql", "5")],
        }));

        reader.ReadScripts().Select(file => (file.Path, Encoding.UTF8.GetString(file.Content.Span))).Should().Equal(
            ("C/a.sql", "3"), ("_/.._/d.sql", "5"), ("_parent/a.sql", "1"), ("_parent/a.sql~2.sql", "2"), ("a_b_c.sql", "4"));
    }

    [Fact]
    public void A_package_of_a_later_version_can_say_more()
    {
        var bytes = Edit(PackageWriter.Write(Content), "manifest.json", text => "{\n  \"new\": { \"a\": [1] }," + text[1..]);

        using var reader = Open(bytes);

        reader.Manifest.Name.Should().Be("Shop");
    }

    [Fact]
    public void A_package_of_a_newer_format_is_refused_even_if_nothing_else_is_known()
    {
        var bytes = Edit(PackageWriter.Write(Content), "manifest.json", _ => """{ "formatVersion": 2, "name": { "other": "shape" } }""");

        ReasonOf(bytes).Should().Be("Its format is 2, and this version of PGDT reads up to 1. Update PGDT.");
    }

    [Theory]
    [InlineData("manifest.json", "")]
    [InlineData("manifest.json", "null")]
    [InlineData("manifest.json", "[]")]
    [InlineData("manifest.json", "{}")]
    [InlineData("manifest.json", """{ "formatVersion": 1 }""")]
    [InlineData("model.json", "{}")]
    [InlineData("model.json", """{ "formatVersion": 1, "elements": [ { "id": "nonsense" } ], "dependencies": [] }""")]
    [InlineData("references.json", """{ "references": [ { "kind": "planet", "name": "a" } ] }""")]
    [InlineData("references.json", """{ "references": null }""")]
    [InlineData("references.json", """{ "references": [ null ] }""")]
    public void A_damaged_part_is_reported(string entry, string content) =>
        ReasonOf(Edit(PackageWriter.Write(Content), entry, _ => content)).Should().Be("It is damaged, or it is not a package of PGDT.");

    [Fact]
    public void A_damaged_file_is_reported()
    {
        var bytes = PackageWriter.Write(Content);

        ReasonOf([]).Should().Contain("damaged");
        ReasonOf("PK, but not a zip file"u8.ToArray()).Should().Contain("damaged");
        ReasonOf(bytes[..^30]).Should().Contain("damaged");
        ReasonOf(Edit(bytes, "manifest.json", text => text.Replace("predeploy/", "../../", StringComparison.Ordinal))).Should().Contain("damaged");
        ReasonOf(Edit(bytes, "model.json", text => text + " ", updateHash: false)).Should().Contain("damaged");
        ReasonOf(Edit(bytes, "manifest.json", text => text.Replace("\"Shop\"", "\"\"", StringComparison.Ordinal))).Should().Contain("damaged");
        ReasonOf(Edit(bytes, "manifest.json", text => text.Replace("\"Shop\"", "\"a\\nb\"", StringComparison.Ordinal))).Should().Contain("damaged");
        ReasonOf(Edit(bytes, "manifest.json", text => Regex.Replace(text, "\"preDeploymentScripts\": \\[[^]]*]", "\"preDeploymentScripts\": [null]"))).Should().Contain("damaged");
    }

    [Theory]
    [InlineData("scripts/../../etc/evil")]
    [InlineData("scripts//etc/evil")]
    [InlineData("scripts/./evil")]
    [InlineData("scripts/C:/evil")]
    [InlineData("scripts/..\\evil")]
    public void A_file_never_leaves_the_folder_where_someone_extracts_it(string name)
    {
        var stream = new MemoryStream();
        stream.Write(PackageWriter.Write(Content));
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            archive.CreateEntry(name);
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData([]));
        ReasonOf(Edit(stream.ToArray(), "manifest.json", text => text.Replace("\"hashes\": {", $"\"hashes\": {{ {JsonSerializer.Serialize(name)}: \"{hash}\",", StringComparison.Ordinal)))
            .Should().Contain("damaged");
    }

    [Theory]
    [InlineData(PackageReader.MaximumEntrySize + 1)]
    [InlineData(10)]
    [InlineData(100_000)]
    public void The_size_of_an_entry_is_checked(int size)
    {
        // In the directory at the end of the file: the size is before the name, that of the header included.
        const int SizeToName = 46 - 24;
        var bytes = PackageWriter.Write(Content);
        var name = bytes.AsSpan().LastIndexOf("model.json"u8);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(name - SizeToName), size);

        ReasonOf(bytes).Should().Contain("damaged");
    }

    [Fact]
    public void A_package_that_someone_damaged_is_read_or_refused()
    {
        string[] pieces = ["", "{", "}", "[", "]", ",", ":", "null", "-1", "1e999", "\"\"", "\"a\"", "\\ud800", "[null]", "{}", "\0", "é", "..", "/", "99999999999999999999"];
        var original = PackageWriter.Write(Everything());
        var (names, read) = (Entries(original), 0);
        Fuzz.Run(3000, random =>
        {
            var bytes = original.ToArray();
            if (random.Next(3) == 0)
            {
                // Anywhere in the file, such as in the directory of the archive.
                for (var change = random.Next(1, 6); change > 0; change--)
                {
                    bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
                }

                bytes = random.Next(4) == 0 ? bytes[..random.Next(bytes.Length)] : bytes;
            }
            else
            {
                var name = names[random.Next(names.Count)];
                var seed = random.Next();
                bytes = Edit(bytes, name, text => Fuzz.Damage(new Random(seed), text, pieces));
            }

            try
            {
                using var reader = Open(bytes);
                reader.ReadModel();
                reader.ReadReferences();
                reader.ReadScripts();
                reader.ReadPreDeploymentScripts();
                reader.ReadPostDeploymentScripts();
                reader.ReadRefactorlog(new());
                Interlocked.Increment(ref read);
            }
            catch (InvalidPackageException exception)
            {
                ProductAssemblies.Render(exception.Reason).Should().NotBeEmpty();
            }
        });
        read.Should().BePositive();

        static List<string> Entries(byte[] package)
        {
            using var archive = new ZipArchive(new MemoryStream(package));
            return [.. archive.Entries.Select(entry => entry.FullName)];
        }
    }

    /// <summary>A content that has each member of the format at least once.</summary>
    private static PackageContent Everything()
    {
        var model = Content.Model.ToBuilder();
        var element = model.Element(new("table", new("app", "external")));
        element.Provider = new(ElementProviderKind.Reference, "Shell");
        model.Element(new("table", new("app", "implied"))).ImpliedBy = element.Id;
        model.Add(new(element.Id, Content.Model.Elements[0].Id, DependencyKind.Soft, IsBreakable: true, Content.Model.Elements[0].Origin));
        return Content with { Model = model.Build(), ServerVersion = "18.1" };
    }

    /// <summary>The members that a schema does not name.</summary>
    private static IEnumerable<string> Undescribed(JToken json, JsonSchema schema)
    {
        schema = schema.ActualSchema;
        return json switch
        {
            JObject value => value.Properties().SelectMany(property =>
                schema.ActualProperties.TryGetValue(property.Name, out var known) ? Undescribed(property.Value, known)
                : schema.AdditionalPropertiesSchema is null ? [property.Path] : []),
            JArray value => value.SelectMany(item => Undescribed(item, schema.Item!)),
            _ => [],
        };
    }

    private static string RepositoryRoot([CallerFilePath] string path = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));

    private static PackageFile File(string path, string text) => new(path, Encoding.UTF8.GetBytes(text));

    private static PackageReader Open(byte[] bytes) => PackageReader.Open(new MemoryStream(bytes));

    private static string ReasonOf(byte[] bytes)
    {
        var read = () =>
        {
            using var reader = Open(bytes);
            reader.ReadModel();
            reader.ReadReferences();
            reader.ReadScripts();
            reader.ReadPreDeploymentScripts();
        };
        return ProductAssemblies.Render(read.Should().Throw<InvalidPackageException>().Which.Reason);
    }

    private static byte[] Edit(byte[] bytes, string name, Func<string, string> edit, bool updateHash = true)
    {
        var (before, after) = ("", "");
        var stream = new MemoryStream();
        stream.Write(bytes);
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = archive.GetEntry(name)!;
            string text;
            using (var reader = new StreamReader(entry.Open()))
            {
                text = reader.ReadToEnd();
            }

            entry.Delete();
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(edit(text));
            (before, after) = (Hash(text), Hash(edit(text)));
        }

        return updateHash && name != "manifest.json"
            ? Edit(stream.ToArray(), "manifest.json", manifest => manifest.Replace(before, after, StringComparison.Ordinal))
            : stream.ToArray();

        static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
