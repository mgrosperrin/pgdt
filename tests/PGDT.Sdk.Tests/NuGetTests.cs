using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using PGDT.Package;

namespace PGDT.Sdk.Tests;

/// <summary>Packages in NuGet packages, made and restored by the real tools (ADR 0011).</summary>
[BuildTest]
public class NuGetTests(SdkFixture sdk)
{
    private const string Shell = "CREATE SCHEMA shell; CREATE TABLE shell.users (id integer CONSTRAINT users_pkey PRIMARY KEY);";
    private const string Plugin = "CREATE SCHEMA plugin; CREATE TABLE plugin.t (id integer CONSTRAINT owner REFERENCES shell.users);";

    [Fact]
    public async Task A_shell_is_packed_and_a_plugin_restores_it()
    {
        var workspace = new Workspace(sdk)
            .Feed()
            .Project("Shell/Shell.pgproj", "<PackageId>Contoso.Shell.Db</PackageId><PackageVersion>2.1.0</PackageVersion><Authors>Contoso</Authors><PackageReadmeFile>README.md</PackageReadmeFile>",
                """<None Include="README.md" Pack="true" PackagePath="/" />""")
            .File("Shell/a.sql", Shell).File("Shell/README.md", "The shell.")
            .Project("Plugin/Plugin.pgproj", items: """<PackageReference Include="contoso.shell.db" Version="[2.1,3.0)" />""")
            .File("Plugin/a.sql", Plugin)
            .Project("All/All.pgproj", items: """
                <PackageReference Include="Contoso.Shell.Db" Version="2.1.0" Mode="Merge" />
                <ProjectReference Include="../Plugin/Plugin.pgproj" Mode="Merge" />
                """)
            .Project("Next/Next.pgproj", items: """<PackageReference Include="Plugin" Version="1.0.0" />""")
            .File("Next/a.sql", "CREATE SCHEMA next; CREATE TABLE next.t (id integer CONSTRAINT owner REFERENCES shell.users);");

        (await PackAsync("Shell")).Should().Contain("Contoso.Shell.Db.2.1.0.nupkg").And.NotContain("warning");
        var first = File.ReadAllBytes(workspace["feed/Contoso.Shell.Db.2.1.0.nupkg"]);
        using (var package = new ZipArchive(new MemoryStream(first)))
        {
            package.Entries.Select(entry => entry.FullName).Should().Contain(["pgpac/Contoso.Shell.Db.pgpac", "build/Contoso.Shell.Db.props", "README.md"]).And.NotContain(name => name.StartsWith("lib/", StringComparison.Ordinal));
        }

        // The same project gives the same bytes, even from nothing.
        Directory.Delete(workspace["Shell/bin"], recursive: true);
        Directory.Delete(workspace["Shell/obj"], recursive: true);
        File.Delete(workspace["feed/Contoso.Shell.Db.2.1.0.nupkg"]);
        await PackAsync("Shell");
        File.ReadAllBytes(workspace["feed/Contoso.Shell.Db.2.1.0.nupkg"]).Should().Equal(first);

        await PackAsync("Plugin");
        Specification("Plugin.1.0.0").Should().Contain("""<dependency id="contoso.shell.db" version="[2.1.0, 3.0.0)" """);
        using (var plugin = workspace.Package("Plugin/bin/Release/Plugin.pgpac"))
        {
            plugin.ReadReferences().Should().Equal(new PackageReference(PackageReferenceKind.Package, "Shell", "2.1.0", NuGetId: "contoso.shell.db"));
        }

        // A project that is referenced is a dependency too.
        await PackAsync("All");
        Specification("All.1.0.0").Should().Contain("""<dependency id="Plugin" version="1.0.0" """).And.Contain("""<dependency id="Contoso.Shell.Db" version="2.1.0" """);
        using (var all = workspace.Package("All/bin/Release/All.pgpac"))
        {
            all.ReadModel().Elements.Where(element => element.IsDeployed).Select(element => element.Id.ToString()).Should().Equal("schema:plugin", "schema:shell", "table:plugin.t", "table:shell.users");
        }

        // NuGet restores the shell for the plugin, but this project does not reference it.
        var (exitCode, output) = await workspace.TryBuildAsync("Next/Next.pgproj");
        exitCode.Should().Be(1);
        output.Should().Contain("a.sql(1,").And.Contain("error PGDT2014");
        Directory.Exists(Path.Combine(sdk.PackagesFolder, "contoso.shell.db")).Should().BeTrue();

        async Task<string> PackAsync(string project)
        {
            var (code, text) = await sdk.RunAsync(workspace.Directory, ["pack", project, "--output", "feed", "-nologo"]);
            code.Should().Be(0, text);
            return text;
        }

        string Specification(string name)
        {
            using var package = ZipFile.OpenRead(workspace[$"feed/{name}.nupkg"]);
            using var reader = new StreamReader(package.Entries.Single(entry => entry.Name.EndsWith(".nuspec", StringComparison.Ordinal)).Open());
            return reader.ReadToEnd();
        }
    }

    [Fact]
    public async Task Versions_can_be_central_and_locked()
    {
        var workspace = new Workspace(sdk)
            .Feed()
            .File("Directory.Packages.props", """
                <Project>
                  <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
                  <ItemGroup><PackageVersion Include="Central.Shell" Version="1.4.0" /></ItemGroup>
                </Project>
                """)
            .Project("Shell/Central.Shell.pgproj", "<Version>1.4.0</Version>").File("Shell/a.sql", Shell)
            .Project("Plugin/Plugin.pgproj", "<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>", """<PackageReference Include="Central.Shell" />""")
            .File("Plugin/a.sql", Plugin);
        var (exitCode, output) = await sdk.RunAsync(workspace.Directory, ["pack", "Shell", "--output", "feed"]);
        exitCode.Should().Be(0, output);

        await workspace.BuildAsync("Plugin/Plugin.pgproj");
        File.ReadAllText(workspace["Plugin/packages.lock.json"]).Should().Contain("Central.Shell").And.Contain("1.4.0");
        await workspace.BuildAsync("Plugin/Plugin.pgproj", "-p:RestoreLockedMode=true");

        // An editor asks what a project references, without building it.
        (exitCode, output) = await sdk.RunAsync(workspace.Directory, ["msbuild", "Plugin/Plugin.pgproj", "-t:PgdtResolveReferences", "-p:DesignTimeBuild=true;BuildProjectReferences=false", "-getItem:PgdtPackage"]);
        exitCode.Should().Be(0, output);
        using var items = JsonDocument.Parse(output);
        var package = items.RootElement.GetProperty("Items").GetProperty("PgdtPackage")[0];
        package.GetProperty("FullPath").GetString().Should().EndWith("Central.Shell.pgpac");
        (package.GetProperty("Mode").GetString(), package.GetProperty("From").GetString(), package.GetProperty("NuGetPackageId").GetString()).Should().Be(("External", "nuget", "Central.Shell"));
    }

    [Fact]
    public async Task A_project_hides_the_package_with_its_name()
    {
        var workspace = new Workspace(sdk)
            .Project("Shell/Hidden.Shell.pgproj").File("Shell/a.sql", Shell)
            .Project("Both/Both.pgproj", items: """
                <ProjectReference Include="../Shell/Hidden.Shell.pgproj" />
                <PackageReference Include="Hidden.Shell" Version="1.0.0" Mode="Merge" />
                """);

        var (exitCode, output) = await workspace.TryBuildAsync("Both/Both.pgproj");

        exitCode.Should().Be(1);
        output.Should().Contain("error PGDT0025: The reference to Hidden.Shell has a Mode");
    }

    [Fact]
    public async Task An_ordinary_package_changes_nothing()
    {
        var workspace = new Workspace(sdk).Feed()
            .File("Tool/Tool.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net11.0</TargetFramework><PackageId>Ordinary.Tool</PackageId><Version>1.0.0</Version>
                    <IncludeBuildOutput>false</IncludeBuildOutput><SuppressDependenciesWhenPacking>true</SuppressDependenciesWhenPacking></PropertyGroup>
                  <ItemGroup><None Include="Tool.csproj" Pack="true" PackagePath="tools/a.txt" /></ItemGroup>
                </Project>
                """)
            .Project("With/With.pgproj", items: """<PackageReference Include="Ordinary.Tool" Version="1.0.0" />""").File("With/a.sql", Shell)
            .Project("Merged/Merged.pgproj", items: """<PackageReference Include="Ordinary.Tool" Version="1.0.0" Mode="Merge" />""");
        var (exitCode, output) = await sdk.RunAsync(workspace.Directory, ["pack", "Tool", "--output", "feed"]);
        exitCode.Should().Be(0, output);

        (exitCode, output) = await workspace.TryBuildAsync("With/With.pgproj");
        exitCode.Should().Be(0, output);
        output.Should().Contain("0 Warning(s)");

        (exitCode, output) = await workspace.TryBuildAsync("Merged/Merged.pgproj");
        exitCode.Should().Be(1);
        output.Should().Contain("error PGDT0025: The reference to Ordinary.Tool has a Mode");
    }

    [Fact]
    public async Task The_sample_builds()
    {
        var workspace = new Workspace(sdk);
        var sample = Path.Combine(SdkFixture.RepositoryRoot(), "samples", "shell-and-plugins");
        foreach (var file in Directory.EnumerateFiles(sample, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(sample, file)))
        {
            if (!file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj") && !file.EndsWith(".nupkg", StringComparison.Ordinal))
            {
                workspace.File(file, File.ReadAllText(Path.Combine(sample, file)));
            }
        }

        // The SDK of this build, from the feed that the fixture adds.
        workspace.File("global.json", $$"""{ "msbuild-sdks": { "PGDT.Sdk": "{{sdk.Version}}" } }""");
        var (exitCode, output) = await sdk.RunAsync(workspace.Directory, ["pack", "Shell", "--output", "feed"]);
        exitCode.Should().Be(0, output);
        (exitCode, output) = await sdk.RunAsync(workspace.Directory, ["build", "Shell.slnx"]);

        exitCode.Should().Be(0, output);
        output.Should().Contain("0 Warning(s)").And.Contain("0 Error(s)");
        using var all = workspace.Package("All/bin/Debug/All.pgpac");
        all.ReadModel().Elements.Where(element => element.IsDeployed).Select(element => element.Id.ToString()).Should()
            .Equal("enum:shell.user_state", "schema:billing", "schema:planning", "schema:shell", "table:billing.invoices", "table:planning.tasks", "table:shell.users");
    }

    [Fact]
    public async Task The_msbuild_of_visual_studio_packs_and_restores_too()
    {
        var program = await sdk.FindVisualStudioAsync();
        Assert.SkipWhen(program is null, "Visual Studio does not have MSBuild.");
        var workspace = new Workspace(sdk)
            .Feed()
            .Project("Shell/Studio.Shell.pgproj").File("Shell/a.sql", Shell)
            .Project("Plugin/Plugin.pgproj", items: """<PackageReference Include="Studio.Shell" Version="1.0.0" />""").File("Plugin/a.sql", Plugin);

        var (exitCode, output) = await sdk.RunAsync(workspace.Directory, ["Shell/Studio.Shell.pgproj", "-restore", "-t:Pack", $"-p:PackageOutputPath={workspace["feed"]}", "-nologo"], program);
        TestContext.Current.TestOutputHelper!.WriteLine(FileVersionInfo.GetVersionInfo(program).FileVersion + "\n" + output);
        exitCode.Should().Be(0, output);
        (exitCode, output) = await sdk.RunAsync(workspace.Directory, ["Plugin/Plugin.pgproj", "-restore", "-t:Build", "-nologo"], program);

        exitCode.Should().Be(0, output);
        using var plugin = workspace.Package("Plugin/bin/Debug/Plugin.pgpac");
        plugin.ReadReferences().Should().Equal(new PackageReference(PackageReferenceKind.Package, "Studio.Shell", "1.0.0", NuGetId: "Studio.Shell"));
    }
}
