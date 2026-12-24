using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PGDT.Core.Modeling;
using PGDT.Package;

namespace PGDT.Cli.Tests;

[UnitTest]
public sealed class CompileCommandTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("pgdt cli é ").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void A_project_gives_its_model()
    {
        WriteFile("schemas/app.sql", "CREATE SCHEMA app;");
        WriteFile("Extensions.sql", "\uFEFFCREATE EXTENSION pg_trgm SCHEMA app;");
        WriteFile("project.json", """
            {
              "schemaVersion": 1,
              "projectDirectory": "obj\\..",
              "output": "obj\\new folder/p.pgpac",
              "properties": { "postgresVersion": 17, "searchPath": ["app", "public"] },
              "items": [
                { "kind": "build", "path": "schemas\\app.sql" },
                { "kind": "build", "path": "Extensions.sql" },
                { "kind": "build", "path": "schemas/app.sql" },
                { "kind": "build", "path": "./schemas/../schemas/app.sql" }
              ],
              "references": [ { "kind": "extension", "name": "pg_trgm" } ]
            }
            """);

        Run("compile", "--manifest", "project.json").Should().Be((ExitCode.Success, "", ""));

        var model = ReadPackage("obj/new folder/p.pgpac").ReadModel();
        model.Elements.Select(element => element.Id.ToString()).Should().Equal("extension:pg_trgm", "schema:app");
        model.Elements[1].Origin!.Path.Should().Be("schemas/app.sql");
        Directory.GetFiles(Path.Combine(_directory, "obj/new folder")).Should().ContainSingle("the temporary file is gone");
    }

    [Fact]
    public void A_package_has_the_files_and_the_references_of_the_project()
    {
        WriteFile("shell/shell.sql", "CREATE SCHEMA shell; CREATE EXTENSION hstore SCHEMA shell;");
        WriteFile("shell/shell.json", """
            { "schemaVersion": 1, "output": "Shell.pgpac", "version": "2.1.0",
              "items": [ { "kind": "build", "path": "shell.sql" } ], "references": [ { "kind": "extension", "name": "hstore" } ] }
            """);
        WriteFile("audit/audit.json", """{ "schemaVersion": 1, "output": "Audit.pgpac", "properties": { "postgresVersion": 15 } }""");
        var absolute = Path.Combine(_directory, "plugin", "sub", "b.sql").Replace("\\", "\\\\", StringComparison.Ordinal);
        WriteFile("plugin/sub/b.sql", "CREATE SCHEMA b;\r\n");
        WriteFile("common/a.sql", "CREATE SCHEMA a;");
        WriteFile("plugin/z.sql", "SELECT 1;");
        WriteFile("plugin/y.sql", "SELECT 2;");
        WriteFile("plugin/plugin.json", $$"""
            {
              "schemaVersion": 1, "output": "bin/x.pgpac", "name": "Plugin", "version": "1.2.3-beta",
              "items": [
                { "kind": "build", "path": "{{absolute}}" },
                { "kind": "build", "path": "../common/a.sql" },
                { "kind": "postDeploy", "path": "z.sql" },
                { "kind": "postDeploy", "path": "y.sql" },
                { "kind": "preDeploy", "path": "y.sql" }
              ],
              "references": [
                { "kind": "package", "path": "..\\shell\\Shell.pgpac", "mode": "merge" },
                { "kind": "package", "path": "../shell/Shell.pgpac", "mode": "merge" },
                { "kind": "package", "path": "../audit/Audit.pgpac" },
                { "kind": "extension", "name": "pg_trgm", "version": "1.6" }
              ]
            }
            """);

        foreach (var manifest in new[] { "shell/shell.json", "audit/audit.json", "plugin/plugin.json" })
        {
            Run("compile", "--manifest", manifest).Should().Be((ExitCode.Success, "", ""));
        }

        using var package = ReadPackage("plugin/bin/x.pgpac");
        (package.Manifest.Name, package.Manifest.Version).Should().Be(("Plugin", "1.2.3-beta"));
        package.ReadScripts().Select(file => file.Path).Should().Equal("_parent/common/a.sql", "sub/b.sql");
        package.ReadScripts()[1].Content.ToArray().Should().Equal("CREATE SCHEMA b;\r\n"u8.ToArray());
        package.ReadPreDeploymentScripts().Select(file => file.Path).Should().Equal("y.sql");
        package.ReadPostDeploymentScripts().Select(file => file.Path).Should().Equal("z.sql", "y.sql");
        package.ReadModel().Elements.Where(element => element.IsDeployed).Select(element => element.Id.ToString())
            .Should().Equal("extension:hstore", "schema:a", "schema:b", "schema:shell");
        package.ReadReferences().Should().Equal(
            new(PackageReferenceKind.Extension, "hstore", "1.8"),
            new(PackageReferenceKind.Extension, "pg_trgm", "1.6"),
            new(PackageReferenceKind.Package, "Audit", "1.0.0"),
            new(PackageReferenceKind.Package, "Shell", "2.1.0", PackageReferenceMode.Merge));
    }

    [Fact]
    public void Packages_that_cannot_be_used_are_reported()
    {
        WriteFile("text.pgpac", "not a package");
        Write("newer.pgpac", "Newer", 19, "schema:a");
        Write("own.pgpac", "p", 18, "schema:a");
        Write("future.pgpac", "Future", 18, "hologram:a");
        Write("gis.pgpac", "Gis", 18, "schema:a", new PackageReference(PackageReferenceKind.Extension, "postgis", "3.5"));
        WriteFile("project.json", """
            {
              "schemaVersion": 1, "output": "p.pgpac",
              "references": [
                { "kind": "package", "path": "text.pgpac" },
                { "kind": "package", "path": "newer.pgpac" },
                { "kind": "package", "path": "own.pgpac" },
                { "kind": "package", "path": "future.pgpac" },
                { "kind": "package", "path": "gis.pgpac" },
                { "kind": "package", "path": "nowhere.pgpac" },
                { "kind": "extension", "name": "hstore", "version": "1.0" }
              ]
            }
            """);

        var (code, _, error) = Run("compile", "--manifest", "project.json");

        code.Should().Be(ExitCode.ProjectErrors);
        error.ReplaceLineEndings("\n").Should().Be("""
            pgdt: warning PGDT3015: The package Gis needs the extension postgis, whose objects PGDT does not know. It cannot check all names. Reference a catalog pack of this extension.
            pgdt: warning PGDT3016: The project asks for version 1.0 of hstore, and its catalog pack describes version 1.8. PGDT uses this pack: it can accept a name that does not exist, or reject one that does.
            future.pgpac(1,1): error PGDT3011: The package cannot be used. It contains a kind of object that this version of PGDT does not know: hologram. Update PGDT.
            newer.pgpac(1,1): error PGDT3014: The package Newer is for PostgreSQL 19, and the project is for PostgreSQL 18, which is older. Raise PostgresVersion in this project, or reference another package.
            nowhere.pgpac(1,1): error PGDT0001: The file cannot be read. It does not exist.
            own.pgpac(1,1): error PGDT3013: Two packages have the name p, among this project and its references. Remove one of the references, or change PackageName in one of the projects.
            text.pgpac(1,1): error PGDT3011: The package cannot be used. It is damaged, or it is not a package of PGDT.

            """);

        void Write(string path, string name, int version, string id, params PackageReference[] references)
        {
            var parts = id.Split(':');
            File.WriteAllBytes(Path.Combine(_directory, path), PackageWriter.Write(new()
            {
                Name = name,
                Version = "1.0.0",
                PostgresVersion = version,
                SearchPath = ["public"],
                Model = Model.Create([new ElementBuilder(new(parts[0], new(parts[1]))).Build()], []),
                References = [.. references],
            }));
        }
    }

    [Fact]
    public void Errors_are_written_as_msbuild_reads_them()
    {
        WriteProject("CREATE SCHEMA app;\nSET work_mem = '1MB';\nDROP SCHEMA \"été\";", "CREATE TABEL t;");

        var (code, output, error) = Run("compile", "--manifest=project.json");

        code.Should().Be(ExitCode.ProjectErrors);
        output.Should().BeEmpty();
        error.ReplaceLineEndings("\n").Should().Be("""
            1.sql(2,1): warning PGDT1012: Setting work_mem has no effect on what a script defines. PGDT ignores it.
            1.sql(3,1): error PGDT1013: DROP SCHEMA has no place in a script that describes the final state. Remove the CREATE statement of the object instead: the deployment finds what to drop.
            2.sql(1,8): error PGDT1001: PostgreSQL does not accept this text: syntax error at or near "TABEL".

            """.ReplaceLineEndings("\n"));
        File.Exists(Path.Combine(_directory, "p.pgpac")).Should().BeFalse();
    }

    [Fact]
    public void Errors_are_written_as_json()
    {
        WriteProject("DROP SCHEMA a;");

        var (code, _, error) = Run("compile", "--manifest", "project.json", "--diagnostics-format", "json");

        code.Should().Be(ExitCode.ProjectErrors);
        using var json = JsonDocument.Parse(error);
        json.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString().Should().Be("PGDT1013");
    }

    [Theory]
    [InlineData("\"noWarn\": [\"PGDT1012\"]", 0, "")]
    [InlineData("\"treatWarningsAsErrors\": true", 1, "1.sql(1,1): error PGDT1012: Setting work_mem has no effect on what a script defines. PGDT ignores it.\n")]
    [InlineData("\"warningsAsErrors\": [\"PGDT1012\"]", 1, "1.sql(1,1): error PGDT1012: Setting work_mem has no effect on what a script defines. PGDT ignores it.\n")]
    public void The_project_chooses_the_severity_of_warnings(string property, int expectedCode, string expected)
    {
        WriteProject([property], "SET work_mem = 1");

        var (code, _, error) = Run("compile", "--manifest", "project.json");

        ((int)code).Should().Be(expectedCode);
        error.ReplaceLineEndings("\n").Should().Be(expected);
    }

    [Theory]
    [InlineData("--locale", "qps-ploc")]
    [InlineData("--locale", "QPS-PLOC")]
    [InlineData(null, "qps-ploc")]
    public void Another_language_changes_only_the_words(string? option, string tag)
    {
        WriteProject("CREATE SCHEMA app; SET work_mem = 1; COMMENT ON SCHEMA app IS 'c';");
        var english = Run("compile", "--manifest", "project.json");
        var model = File.ReadAllBytes(Path.Combine(_directory, "p.pgpac"));

        var other = option is null
            ? RunIn(tag, ["compile", "--manifest", "project.json"], TestContext.Current.CancellationToken)
            : RunIn("en", ["compile", "--manifest", "project.json", option, tag], TestContext.Current.CancellationToken);

        other.Code.Should().Be(english.Code).And.Be(ExitCode.Success);
        File.ReadAllBytes(Path.Combine(_directory, "p.pgpac")).Should().Equal(model);
        other.Error.Should().StartWith("1.sql(1,20): warning PGDT1012: [").And.Contain("work_mem").And.NotContain("Setting");
    }

    [Fact]
    public void Every_error_keeps_its_arguments_in_another_language()
    {
        WriteProject("CREATE SCHEMA pg_a; CREATE SCHEMA b; CREATE SCHEMA b; CREATE EXTENSION hstore SCHEMA nowhere; ALTER TABLE t ADD c int; \\connect d");

        var error = Run("compile", "--manifest", "project.json", "--locale", "qps-ploc").Error;

        error.Should().ContainAll("pg_a", "1.sql(1,35)", "hstore", "ALTER TABLE", "CREATE TABLE", "\\connect");
        error.TrimEnd().Split('\n').Should().OnlyContain(line => line.Contains(": [", StringComparison.Ordinal) && line.TrimEnd().EndsWith(']'));
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    [InlineData("compile", "--help")]
    public void Help_is_an_answer(params string[] arguments)
    {
        var (code, output, error) = Run(arguments);

        (code, error).Should().Be((ExitCode.Success, ""));
        output.Should().ContainAll("--diagnostics-format text|json", "--locale <tag>", "--help", "compile", "Checks the scripts of a project");
        output.Contains("--manifest <path>", StringComparison.Ordinal).Should().Be(arguments[0] == "compile");
        output.Split('\n').Should().OnlyContain(line => line.TrimEnd('\r') == line.TrimEnd());
    }

    [Theory]
    [InlineData("build is not a command.", "build")]
    [InlineData("--manifest is missing.", "compile")]
    [InlineData("--manifest needs a value.", "compile", "--manifest", "--locale", "fr")]
    [InlineData("--manifest needs a value.", "compile", "--manifest", "")]
    [InlineData("--manifest needs a value.", "compile", "--manifest=")]
    [InlineData("--Manifest is not an option of this command.", "compile", "--Manifest=a")]
    [InlineData("A value does not follow an option. Put quotes around a value that has a space or a semicolon.", "compile", "a.json")]
    [InlineData("--help takes no value.", "compile", "--help=no")]
    [InlineData("--diagnostics-format cannot be xml.", "compile", "--manifest", "a", "--diagnostics-format=xml")]
    [InlineData("--locale cannot be not a language.", "compile", "--manifest", "a", "--locale", "not a language")]
    public void Wrong_arguments_are_explained(string reason, params string[] arguments) =>
        Run(arguments).Should().Be((ExitCode.ToolFailure, "", $"pgdt: error PGDT0004: The command line is not right. {reason} Run pgdt --help.{Environment.NewLine}"));

    [Fact]
    public void Without_arguments_the_help_is_shown_but_nothing_was_done()
    {
        var (code, output, _) = Run();

        code.Should().Be(ExitCode.ToolFailure);
        output.Should().Contain("Usage: pgdt <command>").And.Contain("extract");
    }

    [Theory]
    [InlineData("", "Its JSON is not right near $, line 1.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o", "items": [], "items": [] }""", "Its JSON is not right near $.items, line 1.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o", "items": [null] }""", "items[0] cannot be null.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o", "references": [null] }""", "references[0] cannot be null.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o\u0000" }""", "output cannot be NUL.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o", "items": [{ "kind": "build", "path": "\u0000" }] }""", "items[0].path cannot be NUL.")]
    [InlineData("null", "Its JSON is not right near $, line 1.")]
    [InlineData("""{ "schemaVersion": 1 }""", "Its JSON is not right near $, line 1.")]
    [InlineData("{ \"schemaVersion\": 1,\n \"output\": \"o\", \"itemz\": [] }", "Its JSON is not right near $.itemz, line 2.")]
    [InlineData("""{ "schemaVersion": 1, "output": null }""", "Its JSON is not right near $.output, line 1.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o", "items": [{ "kind": "sql", "path": "a" }] }""", "Its JSON is not right near $.items[0].kind, line 1.")]
    [InlineData("""{ "schemaVersion": 2, "output": "o" }""", "Its version is 2, and this version of PGDT reads version 1.")]
    [InlineData("""{ "schemaVersion": 1, "output": "" }""", "output is missing.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o", "properties": { "postgresVersion": 14 } }""", "properties.postgresVersion cannot be 14.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o", "properties": { "searchPath": ["pg_catalog"] } }""", "properties.searchPath cannot be pg_catalog.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o", "properties": { "searchPath": [null] } }""", "properties.searchPath cannot be null.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o", "items": [{ "kind": "build", "path": "" }] }""", "items[0].path is missing.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o", "items": [{ "kind": "refactorlog", "path": "a" }] }""",
        "This version of PGDT does not support the value refactorlog of items[0].kind yet.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o", "references": [{ "kind": "package", "name": "a", "mode": "merge" }] }""", "references[0].path is missing.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o", "name": "" }""", "name is missing.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o", "version": "" }""", "version is missing.")]
    [InlineData("""{ "schemaVersion": 1, "output": "o", "references": [{ "kind": "extension" }] }""", "references[0].name is missing.")]
    public void A_wrong_manifest_is_explained(string manifest, string reason)
    {
        WriteFile("project.json", manifest);

        Run("compile", "--manifest", "project.json").Should().Be(
            (ExitCode.ToolFailure, "", $"project.json(1,1): error PGDT0003: The build manifest cannot be used. {reason}{Environment.NewLine}"));
    }

    [Fact]
    public void Files_that_cannot_be_used_are_reported()
    {
        WriteFile("old.pack", """{"formatVersion":1,"content":{"info":{"postgresVersion":16,"serverVersion":"16.0","extension":"mine","extensionVersion":"1.0"}}}""");
        WriteFile("wrong.pack", "{}");
        WriteFile("twice.pack", """{"formatVersion":1,"content":{"info":{"postgresVersion":18,"serverVersion":"18.0","extension":"twice","extensionVersion":"1.0"},"types":[{"name":"@.a"},{"name":"@.a"}]}}""");
        File.WriteAllBytes(Path.Combine(_directory, "latin.sql"), [.. "-- "u8, 0xE9, .. "\n"u8]);
        WriteFile("project.json", """
            {
              "schemaVersion": 1,
              "output": "p.pgpac",
              "items": [ { "kind": "build", "path": "latin.sql" }, { "kind": "build", "path": "nowhere/a.sql" } ],
              "references": [
                { "kind": "extension", "name": "postgis" },
                { "kind": "extension", "path": "old.pack" },
                { "kind": "extension", "path": "wrong.pack" },
                { "kind": "extension", "path": "twice.pack" },
                { "kind": "extension", "path": "nowhere.pack" }
              ]
            }
            """);

        var (code, _, error) = Run("compile", "--manifest", "project.json");

        code.Should().Be(ExitCode.ProjectErrors);
        error.ReplaceLineEndings("\n").Should().Be("""
            pgdt: error PGDT3007: PGDT has no catalog pack of postgis for PostgreSQL 18. Correct the name, or make a pack from a database that has the extension.
            latin.sql(1,1): error PGDT0002: The file is not in UTF-8. Save it in this encoding. Offset of the first wrong byte: 3.
            nowhere.pack(1,1): error PGDT0001: The file cannot be read. It does not exist.
            nowhere/a.sql(1,1): error PGDT0001: The file cannot be read. It does not exist.
            old.pack(1,1): error PGDT3006: The catalog pack describes mine for PostgreSQL 16, and the project is for PostgreSQL 18. Use the pack of this version.
            twice.pack(1,1): error PGDT3005: The file is not a catalog pack of an extension that this version of PGDT can read. Make it again from a database that has the extension.
            wrong.pack(1,1): error PGDT3005: The file is not a catalog pack of an extension that this version of PGDT can read. Make it again from a database that has the extension.

            """);
    }

    [Fact]
    public void A_manifest_or_a_result_that_the_disk_refuses_is_reported()
    {
        Run("compile", "--manifest", "nowhere.json").Should().Be(
            (ExitCode.ToolFailure, "", $"nowhere.json(1,1): error PGDT0001: The file cannot be read. It does not exist.{Environment.NewLine}"));

        WriteProject("CREATE SCHEMA a");
        Directory.CreateDirectory(Path.Combine(_directory, "p.pgpac"));
        var (code, _, error) = Run("compile", "--manifest", "project.json");
        code.Should().Be(ExitCode.ToolFailure);
        error.Should().Contain("PGDT0006").And.Contain("p.pgpac").And.NotContain("   at ");
        File.Exists(Path.Combine(_directory, "p.pgpac.tmp")).Should().BeFalse();
    }

    [Fact]
    public void A_command_can_be_stopped()
    {
        WriteProject("CREATE SCHEMA a");

        RunIn(null, ["compile", "--manifest", "project.json"], new CancellationToken(canceled: true)).Should().Be((ExitCode.ToolFailure, "", ""));
        File.Exists(Path.Combine(_directory, "p.pgpac")).Should().BeFalse();
    }

    [Fact]
    public async Task The_program_writes_utf8_and_returns_the_exit_code()
    {
        WriteProject("DROP SCHEMA a; CREATE SCHEMA \"été\"; CREATE SCHEMA \"été\";");
        var start = new ProcessStartInfo("dotnet", [typeof(CommandLineTool).Assembly.Location, "compile", "--manifest", "project.json"])
        {
            WorkingDirectory = _directory,
            RedirectStandardError = true,
            StandardErrorEncoding = new UTF8Encoding(false, throwOnInvalidBytes: true),
        };

        using var process = Process.Start(start)!;
        var error = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        process.ExitCode.Should().Be(1);
        error.Should().StartWith("1.sql(1,1): error PGDT1013: ").And.Contain("PGDT2002: été is already defined");
    }

    private PackageReader ReadPackage(string path) => PackageReader.Open(new MemoryStream(File.ReadAllBytes(Path.Combine(_directory, path))));

    private void WriteProject(params string[] scripts) => WriteProject([], scripts);

    private void WriteProject(string[] properties, params string[] scripts)
    {
        foreach (var (index, script) in scripts.Index())
        {
            WriteFile($"{index + 1}.sql", script);
        }

        var items = string.Join(", ", scripts.Select((_, index) => $$"""{ "kind": "build", "path": "{{index + 1}}.sql" }"""));
        WriteFile("project.json", $$"""
            { "schemaVersion": 1, "output": "p.pgpac", "properties": { {{string.Join(", ", properties)}} }, "items": [ {{items}} ] }
            """);
    }

    private void WriteFile(string path, string text)
    {
        var fullPath = Path.Combine(_directory, path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, text, new UTF8Encoding(false));
    }

    private (ExitCode Code, string Output, string Error) Run(params string[] arguments) => RunIn(null, arguments, TestContext.Current.CancellationToken);

    private (ExitCode Code, string Output, string Error) RunIn(string? language, string[] arguments, CancellationToken cancellationToken)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = new CommandLineTool(output, error, TextReader.Null, _directory, name => name == CommandLineTool.LanguageVariable ? language : null).Run(arguments, cancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
