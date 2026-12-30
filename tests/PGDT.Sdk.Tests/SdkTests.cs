using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using PGDT.Package;

namespace PGDT.Sdk.Tests;

/// <summary>Projects built with the SDK, as a user does it.</summary>
[BuildTest]
public partial class SdkTests(SdkFixture sdk)
{
    [Fact]
    public async Task A_project_is_built_only_when_something_changed()
    {
        var workspace = new Workspace(sdk)
            .Project("Shop.pgproj", "<PackageVersion>1.2.0-beta</PackageVersion><SearchPath>app;public</SearchPath><PostgresVersion>17</PostgresVersion>",
                """<PreDeploy Include="before/b.sql;before/a.sql" /><PostDeploy Include="after.sql" />""")
            .File("schemas/app.sql", "CREATE SCHEMA app;")
            .File("before/a.sql", "SELECT 1;").File("before/b.sql", "SELECT 2;").File("after.sql", "SELECT 3;");

        await workspace.BuildAsync("Shop.pgproj");
        using (var package = workspace.Package("bin/Debug/Shop.pgpac"))
        {
            (package.Manifest.Name, package.Manifest.Version, package.Manifest.PostgresVersion).Should().Be(("Shop", "1.2.0-beta", 17));
            package.Manifest.SearchPath.Should().Equal("app", "public");
            package.ReadScripts().Select(file => file.Path).Should().Equal("schemas/app.sql");
            package.ReadPreDeploymentScripts().Select(file => file.Path).Should().Equal("before/b.sql", "before/a.sql");
            package.ReadPostDeploymentScripts().Select(file => file.Path).Should().Equal("after.sql");
        }

        var first = File.ReadAllBytes(workspace["bin/Debug/Shop.pgpac"]);
        var time = File.GetLastWriteTimeUtc(workspace["obj/Debug/Shop.pgpac"]);
        (await workspace.BuildAsync("Shop.pgproj", "-v:n")).Should().Contain("Skipping target \"CoreCompile\"");
        File.GetLastWriteTimeUtc(workspace["obj/Debug/Shop.pgpac"]).Should().Be(time);

        workspace.File("schemas/app.sql", "CREATE SCHEMA app; COMMENT ON SCHEMA app IS 'new';");
        await workspace.BuildAsync("Shop.pgproj");
        Elements(workspace, "bin/Debug/Shop.pgpac").Should().Equal("schema:app");
        File.ReadAllBytes(workspace["bin/Debug/Shop.pgpac"]).Should().NotEqual(first);

        // A new file is older than the package when it is copied from elsewhere.
        workspace.File("schemas/old.sql", "CREATE SCHEMA old;");
        File.SetLastWriteTimeUtc(workspace["schemas/old.sql"], new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await workspace.BuildAsync("Shop.pgproj");
        Elements(workspace, "bin/Debug/Shop.pgpac").Should().Equal("schema:app", "schema:old");

        // Another version of the SDK is a new compiler, even if its files are older than the package.
        var tools = Path.Combine(sdk.PackagesFolder, "pgdt.sdk", sdk.Version, "tools");
        foreach (var file in Directory.GetFiles(tools, "*", SearchOption.AllDirectories))
        {
            var copy = workspace[Path.Combine("other tools", Path.GetRelativePath(tools, file))];
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
            File.SetLastWriteTimeUtc(copy, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }

        var otherTools = $"-p:PgdtToolsDirectory={workspace["other tools"]}/";
        (await workspace.BuildAsync("Shop.pgproj", "-v:n", otherTools)).Should().NotContain("Skipping target \"CoreCompile\"");
        (await workspace.BuildAsync("Shop.pgproj", "-v:n", otherTools)).Should().Contain("Skipping target \"CoreCompile\"");

        File.Delete(workspace["schemas/old.sql"]);
        workspace.File("schemas/app.sql", "CREATE SCHEMA app;");
        await workspace.BuildAsync("Shop.pgproj", "-t:Rebuild");
        File.ReadAllBytes(workspace["bin/Debug/Shop.pgpac"]).Should().Equal(first, "the same project gives the same bytes");

        await workspace.BuildAsync("Shop.pgproj", "-t:Clean");
        Directory.GetFiles(workspace.Directory, "*.pgpac", SearchOption.AllDirectories).Should().BeEmpty();
        Directory.GetFiles(workspace.Directory, "*.build.json", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public async Task Errors_and_warnings_come_from_msbuild()
    {
        var workspace = new Workspace(sdk).Project("Shop.pgproj").File("a b/é.sql", "CREATE SCHEMA app;\nSET work_mem = 1;");

        // Paths are complete, as for C#, and an IDE can open them.
        var script = workspace["a b/é.sql"];
        (await workspace.BuildAsync("Shop.pgproj")).Should().Contain(script + "(2,1): warning PGDT1012: Setting work_mem has no effect").And.Contain("1 Warning(s)");
        (await workspace.BuildAsync("Shop.pgproj", "-t:Rebuild", "-p:NoWarn=PGDT1012")).Should().NotContain("PGDT1012: ").And.Contain("0 Warning(s)");
        foreach (var property in new[] { "TreatWarningsAsErrors=true", "WarningsAsErrors=PGDT1012" })
        {
            var (exitCode, output) = await workspace.TryBuildAsync("Shop.pgproj", $"-p:{property}");
            exitCode.Should().Be(1);
            output.Should().Contain(script + "(2,1): error PGDT1012: ").And.Contain("1 Error(s)");
        }

        // What only a call would tell is a warning, and a project can refuse it.
        workspace.File("f.sql", "CREATE FUNCTION f() RETURNS void LANGUAGE plpgsql AS 'BEGIN DELETE FROM missing; END';");
        (await workspace.BuildAsync("Shop.pgproj", "-t:Rebuild", "-p:NoWarn=PGDT1012")).Should().Contain("f.sql(1,73): warning PGDT2014: ").And.Contain("1 Warning(s)");
        (await workspace.BuildAsync("Shop.pgproj", "-t:Rebuild", "-p:NoWarn=PGDT1012", "-p:CheckPlpgsqlBodies=false")).Should().Contain("0 Warning(s)");
        File.Delete(Path.Combine(workspace.Directory, "f.sql"));

        // The language of an IDE reaches the compiler.
        (await workspace.BuildAsync("Shop.pgproj", "-t:Rebuild", "-p:PreferredUILang=qps-ploc")).Should().Contain("warning PGDT1012: [");

        (await workspace.BuildAsync("Shop.pgproj", "-t:Rebuild", "-p:GenerateFullPaths=false")).Should().Contain("a b/é.sql(2,1): warning PGDT1012: ").And.NotContain(script + "(");
    }

    [Theory]
    [InlineData("<PostgresVersion>last</PostgresVersion>", "", "error PGDT0008: PostgresVersion cannot be last. Correct it in the project file.")]
    [InlineData("<PostgresVersion>12</PostgresVersion>", "", "error PGDT0003: The build manifest cannot be used. properties.postgresVersion cannot be 12.")]
    [InlineData("", """<ArtifactReference Include="a.pgpac" Mode="Copy" />""", "error PGDT0008: Mode cannot be Copy. Correct it in the project file.")]
    [InlineData("", """<ArtifactReference Include="a.pgpac" />""", "a.pgpac(1,1): error PGDT0001: The file cannot be read. It does not exist.")]
    [InlineData("", """<RoleReference Include="app_owner" />""", "roles.sql(1,69): error PGDT2072: The project does not declare the role app_reader. Add <RoleReference Include=\"app_reader\" /> to the project file, or correct the name.")]
    [InlineData("", """<ExtensionReference Include="nothing" />""", "error PGDT3007: PGDT has no catalog pack of nothing for PostgreSQL 18.")]
    public async Task What_is_wrong_in_a_project_file_is_explained(string properties, string items, string expected)
    {
        var (exitCode, output) = await new Workspace(sdk).Project("Shop.pgproj", properties, items)
            .File("roles.sql", items.Contains("RoleReference", StringComparison.Ordinal) ? "CREATE SCHEMA a AUTHORIZATION app_owner; GRANT USAGE ON SCHEMA a TO app_reader;" : "").TryBuildAsync("Shop.pgproj");

        exitCode.Should().Be(1);
        output.Should().Contain(expected).And.Contain("1 Error(s)");
    }

    [Fact]
    public async Task Projects_and_packages_can_be_referenced()
    {
        var workspace = new Workspace(sdk)
            .Project("Shell/Shell.pgproj", "<PackageName>Contoso.Shell</PackageName>", """<ExtensionReference Include="hstore" Version="1.8" />""")
            .File("Shell/shell.sql", "CREATE SCHEMA shell; CREATE EXTENSION hstore SCHEMA shell;")
            .Project("Plugin/Plugin.pgproj", items: """<ProjectReference Include="../Shell/Shell.pgproj" />""")
            .File("Plugin/plugin.sql", "CREATE EXTENSION citext SCHEMA shell;")
            .Project("All/All.pgproj", items: """
                <ProjectReference Include="../Shell/Shell.pgproj" Mode="Merge" />
                <ArtifactReference Include="../Plugin/bin/Debug/Plugin.pgpac" Mode="merge" />
                """);

        // The extension of the plugin is not referenced yet. The shell is built first, without being asked.
        var (exitCode, output) = await workspace.TryBuildAsync("Plugin/Plugin.pgproj");
        exitCode.Should().Be(1);
        output.Should().Contain("plugin.sql(1,18): error PGDT3001").And.NotContain("PGDT2005");
        workspace.Project("Plugin/Plugin.pgproj", items: """<ProjectReference Include="../Shell/Shell.pgproj" /><ExtensionReference Include="citext" />""");
        await workspace.BuildAsync("Plugin/Plugin.pgproj");

        Deployed(workspace, "Plugin/bin/Debug/Plugin.pgpac").Should().Equal("extension:citext");
        using (var plugin = workspace.Package("Plugin/bin/Debug/Plugin.pgpac"))
        {
            plugin.ReadReferences().Should().Equal(
                new PackageReference(PackageReferenceKind.Extension, "citext", "1.8"), new PackageReference(PackageReferenceKind.Package, "Contoso.Shell", "1.0.0"));
        }

        await workspace.BuildAsync("All/All.pgproj");
        Deployed(workspace, "All/bin/Debug/All.pgpac").Should().Equal("extension:citext", "extension:hstore", "schema:shell");

        // A change in the shell reaches those that use it.
        workspace.File("Shell/shell.sql", "CREATE SCHEMA other;");
        (exitCode, output) = await workspace.TryBuildAsync("Plugin/Plugin.pgproj");
        exitCode.Should().Be(1);
        output.Should().Contain("plugin.sql(1,18): error PGDT2005: The schema shell does not exist.");
    }

    [Fact]
    public async Task A_project_can_list_its_files_itself()
    {
        var workspace = new Workspace(sdk)
            .Project("Shop.pgproj", "<EnableDefaultItems>false</EnableDefaultItems>", """<Build Include="a.sql" />""")
            .File("a.sql", "CREATE SCHEMA a;").File("b.sql", "CREATE SCHEMA b;");

        await workspace.BuildAsync("Shop.pgproj", "--configuration", "Release");

        Elements(workspace, "bin/Release/Shop.pgpac").Should().Equal("schema:a");
    }

    [Fact]
    public async Task A_project_lives_in_a_repository_with_other_projects()
    {
        // What such a file has is often about C#, but it can also be about databases.
        var workspace = new Workspace(sdk)
            .File("Directory.Build.props", """
                <Project><PropertyGroup>
                  <TargetFramework>net11.0</TargetFramework><TargetFrameworks>net8.0;net9.0</TargetFrameworks><RuntimeIdentifier>linux-x64</RuntimeIdentifier><GenerateDocumentationFile>true</GenerateDocumentationFile><DebugType>embedded</DebugType>
                  <NoWarn>CS1591;PGDT1012</NoWarn><WarningsAsErrors>nullable</WarningsAsErrors><PostgresVersion>16</PostgresVersion>
                  <DefaultSchema>shop</DefaultSchema><Version>3.2.1</Version>
                </PropertyGroup></Project>
                """)
            .Project("Shop/Shop.pgproj").File("Shop/a.sql", "CREATE SCHEMA shop; SET work_mem = 1; CREATE EXTENSION plpgsql;");

        (await workspace.BuildAsync("Shop/Shop.pgproj")).Should().Contain("0 Warning(s)");

        using var package = workspace.Package("Shop/bin/Debug/Shop.pgpac");
        (package.Manifest.PostgresVersion, package.Manifest.Version).Should().Be((16, "3.2.1"));
        package.Manifest.SearchPath.Should().Equal("shop");

        // A command for the whole repository goes through it.
        foreach (var command in new[] { "pack", "publish", "test" })
        {
            var (exitCode, output) = await sdk.RunAsync(workspace.Directory, [command, "Shop/Shop.pgproj"]);
            exitCode.Should().Be(0, output);
        }
    }

    [Fact]
    public async Task An_application_can_reference_its_database()
    {
        // The database is built first, and is not an assembly that the application uses.
        var workspace = new Workspace(sdk)
            .Project("Shop/Shop.pgproj").File("Shop/a.sql", "CREATE SCHEMA shop;")
            .File("App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType><UseAppHost>false</UseAppHost></PropertyGroup>
                  <ItemGroup><ProjectReference Include="../Shop/Shop.pgproj" /></ItemGroup>
                </Project>
                """)
            .File("App/Program.cs", "System.Console.WriteLine();");

        (await workspace.BuildAsync("App/App.csproj")).Should().Contain("0 Warning(s)");

        Elements(workspace, "Shop/bin/Debug/Shop.pgpac").Should().Equal("schema:shop");
        File.Exists(workspace["App/bin/Debug/net11.0/App.dll"]).Should().BeTrue();
    }

    [Fact]
    public async Task An_editor_can_ask_what_a_project_has_without_building_it()
    {
        var workspace = new Workspace(sdk)
            .Project("Shell/Shell.pgproj").File("Shell/wrong.sql", "CREATE;")
            .Project("Shop.pgproj", "<DefaultItemExcludes>$(DefaultItemExcludes);Shell/**</DefaultItemExcludes>", """<ProjectReference Include="Shell/Shell.pgproj" />""")
            .File("also wrong.sql", "CREATE;");

        var (exitCode, output) = await sdk.RunAsync(workspace.Directory,
            ["msbuild", "Shop.pgproj", "-restore", "-t:PgdtWriteBuildManifest", "-p:DesignTimeBuild=true;BuildProjectReferences=false", "-getItem:PgdtBuildManifestFile"]);

        exitCode.Should().Be(0, output);
        using var items = JsonDocument.Parse(output);
        var path = items.RootElement.GetProperty("Items").GetProperty("PgdtBuildManifestFile")[0].GetProperty("FullPath").GetString()!;
        using var manifest = JsonDocument.Parse(File.ReadAllText(path));
        manifest.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("path").GetString()).Should().Equal("also wrong.sql");
        manifest.RootElement.GetProperty("references")[0].GetProperty("path").GetString().Should().EndWith("Shell.pgpac");
        Directory.GetFiles(workspace.Directory, "*.pgpac", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public async Task A_project_is_built_before_it_is_compared()
    {
        var workspace = new Workspace(sdk)
            .Project("Shop/Shop.pgproj").File("Shop/a.sql", "CREATE SCHEMA app; CREATE SCHEMA more;")
            .Project("Old/Old.pgproj").File("Old/a.sql", "CREATE SCHEMA app;")
            .Project("Wrong/Wrong.pgproj").File("Wrong/a.sql", "CREATE;");

        // The first build extracts the SDK, with the compiler in it.
        await workspace.BuildAsync("Old/Old.pgproj");
        var tool = Path.Combine(sdk.PackagesFolder, "pgdt.sdk", sdk.Version, "tools", "compiler", "PGDT.Cli.dll");

        var (exitCode, output) = await sdk.RunAsync(workspace.Directory, [tool, "compare", "--source", "Shop/Shop.pgproj", "--target", "Old/bin/Debug/Old.pgpac", "--fail-on-diff"]);
        exitCode.Should().Be(2, output);
        output.Should().Contain("+ The schema more is missing from the target.").And.NotContain("schema app");

        (exitCode, output) = await sdk.RunAsync(workspace.Directory, [tool, "compare", "--source", "Wrong/Wrong.pgproj", "--target", "Old/Old.pgproj"]);
        exitCode.Should().Be(1, output);
        output.Should().Contain("error PGDT1001").And.Contain("error PGDT0016: ").And.Contain("The project does not build.");

        // The build speaks the language of the command.
        (_, output) = await sdk.RunAsync(workspace.Directory, [tool, "compare", "--source", "Wrong/Wrong.pgproj", "--target", "Old/Old.pgproj", "--locale", "qps-ploc"]);
        output.Should().Contain("error PGDT1001: [");
    }

    [Fact]
    public async Task A_project_remembers_its_renames()
    {
        var workspace = new Workspace(sdk)
            .Project("Shop/Shop.pgproj").File("Shop/a.sql", "CREATE TABLE a (id int); -- a\n")
            .Project("Old/Old.pgproj").File("Old/a.sql", "CREATE TABLE a (id int);");
        await workspace.BuildAsync("Old/Old.pgproj");
        await workspace.BuildAsync("Shop/Shop.pgproj");

        await RunAsync(0, "refactor", "rename", "--project", "Shop/Shop.pgproj", "--element", "a", "--to", "b");
        File.ReadAllText(workspace["Shop/a.sql"]).Should().Be("CREATE TABLE b (id int); -- a\n");
        (await RunAsync(0, "refactor", "list", "--project", "Shop/Shop.pgproj")).Should().Contain("public.a").And.Contain("public.b");

        // The new file is part of the project, and the package has what it says.
        (await RunAsync(2, "compare", "--source", "Shop/Shop.pgproj", "--target", "Old/Old.pgproj", "--fail-on-diff")).Should().Contain("The table public.a has the new name public.b.");
        using (var package = workspace.Package("Shop/bin/Debug/Shop.pgpac"))
        {
            package.ReadRefactorlog(new()).Operations.Should().ContainSingle();
        }

        await RunAsync(0, "refactor", "prune", "--project", "Shop/Shop.pgproj", "--all", "--yes");
        await workspace.BuildAsync("Shop/Shop.pgproj");
        using (var package = workspace.Package("Shop/bin/Debug/Shop.pgpac"))
        {
            package.ReadRefactorlog(new()).Operations.Should().BeEmpty();
        }

        async Task<string> RunAsync(int expected, params string[] arguments)
        {
            var tool = Path.Combine(sdk.PackagesFolder, "pgdt.sdk", sdk.Version, "tools", "compiler", "PGDT.Cli.dll");
            var (exitCode, output) = await sdk.RunAsync(workspace.Directory, [tool, .. arguments]);
            exitCode.Should().Be(expected, output);
            return output;
        }
    }

    [Fact]
    public async Task A_machine_without_the_runtime_gets_one_clear_error()
    {
        // The same program, in a folder where no runtime is installed.
        var workspace = new Workspace(sdk).Project("Shop.pgproj");
        var program = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        var installed = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
        Directory.CreateDirectory(workspace["other"]);
        File.Copy(Path.Combine(installed, program), workspace[$"other/{program}"]);
        foreach (var file in Directory.GetFiles(Path.Combine(installed, "host", "fxr"), "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(workspace["other"], Path.GetRelativePath(installed, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        var (exitCode, output) = await workspace.TryBuildAsync("Shop.pgproj", $"-p:PgdtDotNetHost={workspace[$"other/{program}"]}");

        exitCode.Should().Be(1);
        output.Should().Contain("error PGDT0007: Building a database project needs the .NET 11.0 runtime or a later one").And.Contain("1 Error(s)");
        output.Should().NotContain("You must install").And.NotContain("MSB6006");

        (exitCode, output) = await workspace.TryBuildAsync("Shop.pgproj", $"-p:PgdtDotNetHost={workspace["nowhere"]}");
        exitCode.Should().Be(1);
        output.Should().Contain("error PGDT0007: The program dotnet was not found.").And.Contain("1 Error(s)");
    }

    [Fact]
    public async Task The_msbuild_of_visual_studio_builds_the_same_package()
    {
        var program = await sdk.FindVisualStudioAsync();
        Assert.SkipWhen(program is null, "Visual Studio does not have MSBuild.");
        var workspace = new Workspace(sdk).Project("Shop.pgproj").File("a.sql", "CREATE SCHEMA a;");
        await workspace.BuildAsync("Shop.pgproj");
        var expected = File.ReadAllBytes(workspace["bin/Debug/Shop.pgpac"]);

        var (exitCode, output) = await sdk.RunAsync(workspace.Directory, ["Shop.pgproj", "-restore", "-t:Rebuild", "-nologo"], program!);

        TestContext.Current.TestOutputHelper!.WriteLine(FileVersionInfo.GetVersionInfo(program!).FileVersion + "\n" + output);
        exitCode.Should().Be(0, output);
        File.ReadAllBytes(workspace["bin/Debug/Shop.pgpac"]).Should().Equal(expected);
    }

    [Fact]
    public async Task Visual_studio_gets_what_a_project_can_do_and_the_command_line_does_not()
    {
        var program = await sdk.FindVisualStudioAsync();
        Assert.SkipWhen(program is null, "Visual Studio does not have MSBuild.");
        var workspace = new Workspace(sdk).Project("Shop.pgproj").File("a.sql", "CREATE SCHEMA a;");
        await workspace.BuildAsync("Shop.pgproj");
        string[] query = ["Shop.pgproj", "-getItem:ProjectCapability", "-getItem:PropertyPageSchema", "-nologo"];

        var (_, commandLine) = await sdk.RunAsync(workspace.Directory, query, program!);
        var (exitCode, output) = await sdk.RunAsync(workspace.Directory, [.. query, "-p:BuildingInsideVisualStudio=true"], program!);

        Identities(commandLine, "ProjectCapability").Should().NotContain("PGDT");
        exitCode.Should().Be(0, output);
        var rules = Identities(output, "PropertyPageSchema");
        Assert.SkipWhen(rules.Count == 0, "Visual Studio does not have the .NET project system.");
        Identities(output, "ProjectCapability").Should().Contain(["PGDT", "ProjectPropertiesEditor", "ProjectReferences", "PackageReferences"])
            .And.NotContain(["AssemblyReferences", "LaunchProfiles", "FolderPublish"]);
        // Those of .NET are not ours to judge: some of them do not exist.
        var shipped = Directory.GetFiles(Path.Combine(SdkFixture.RepositoryRoot(), "src", "PGDT.Sdk", "Sdk", "VisualStudio"), "*.xaml").Select(Path.GetFileName);
        rules.Where(rule => rule.StartsWith(sdk.PackagesFolder, StringComparison.OrdinalIgnoreCase)).Should().OnlyContain(rule => File.Exists(rule))
            .And.Subject.Select(Path.GetFileName).Should().BeEquivalentTo(shipped);

        static List<string> Identities(string json, string type)
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            return [.. document.RootElement.GetProperty("Items").GetProperty(type).EnumerateArray().Select(item => item.GetProperty("Identity").GetString()!)];
        }
    }

    [Fact]
    public void Every_error_of_the_tasks_has_a_page()
    {
        var root = SdkFixture.RepositoryRoot();
        var pages = Path.Combine(root, "docs", "user", "diagnostics");
        var codes = Code().Matches(File.ReadAllText(Path.Combine(root, "src", "PGDT.Build", "BuildStrings.resx"))).Select(match => match.Groups[1].Value).ToHashSet();

        codes.Should().NotBeEmpty().And.BeSubsetOf(Directory.GetFiles(pages).Select(page => Path.GetFileNameWithoutExtension(page)));
    }

    [GeneratedRegex("<value>(PGDT[0-9]{4}): ")]
    private static partial Regex Code();

    private static IEnumerable<string> Elements(Workspace workspace, string path)
    {
        using var package = workspace.Package(path);
        return package.ReadModel().Elements.Select(element => element.Id.ToString());
    }

    private static IEnumerable<string> Deployed(Workspace workspace, string path)
    {
        using var package = workspace.Package(path);
        return package.ReadModel().Elements.Where(element => element.IsDeployed).Select(element => element.Id.ToString());
    }
}
