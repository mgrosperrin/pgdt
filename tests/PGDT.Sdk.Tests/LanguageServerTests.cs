using PGDT.LanguageServer;
using Server = PGDT.LanguageServer.Workspace;

namespace PGDT.Sdk.Tests;

/// <summary>The language server asks the real MSBuild what a project has, before any build.</summary>
[BuildTest]
public class LanguageServerTests(SdkFixture sdk)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Projects_have_the_same_files_and_references_as_in_a_build()
    {
        var workspace = new Workspace(sdk)
            .File("Directory.Build.props", "<Project><PropertyGroup><PostgresVersion>17</PostgresVersion></PropertyGroup></Project>")
            .Project("shell/Shell.pgproj").File("shell/users.sql", "CREATE TABLE users (id int);")
            .Project("plugin/Plugin.pgproj", "<SearchPath>app;public</SearchPath>", """
                <ProjectReference Include="../shell/Shell.pgproj" />
                <Build Remove="drafts/**" Condition="'$(PostgresVersion)' == '17'" />
                """)
            .File("plugin/v.sql", "CREATE SCHEMA app; CREATE VIEW app.v AS SELECT id FROM users;").File("plugin/drafts/x.sql", "nonsense");
        using var evaluator = new MSBuildEvaluator(new Dictionary<string, string> { ["NUGET_PACKAGES"] = sdk.PackagesFolder, ["DOTNET_CLI_UI_LANGUAGE"] = "en" });
        await using var server = new Server(evaluator, _ => { });

        server.AddFolder(workspace.Directory);
        var plugin = (await server.FindAsync(workspace["plugin/Plugin.pgproj"], Token))!;
        plugin.Should().NotBeNull(string.Join("; ", server.Projects.Select(project => $"{project.Name}: {project.Problem}")));

        plugin.Diagnostics.Should().BeEmpty();
        plugin.Compilation.Paths.Should().Equal("v.sql");
        plugin.Manifest.Options.PostgresVersion.Should().Be(17);
        plugin.Manifest.Options.SearchPath.Should().Equal("app", "public");
        plugin.Model.Elements.Select(element => element.Id.ToString()).Should().Contain(["table:public.users", "view:app.v"]);
        Directory.Exists(workspace["shell/bin"]).Should().BeFalse("nothing is built");

        // The condition is not true any more.
        workspace.File("Directory.Build.props", "<Project><PropertyGroup><PostgresVersion>18</PostgresVersion></PropertyGroup></Project>");
        server.FilesChanged([(workspace["Directory.Build.props"], FileChange.Changed)]);
        await server.IdleAsync();
        (await server.FindAsync(workspace["plugin/Plugin.pgproj"], Token))!.Compilation.Paths.Should().Equal("drafts/x.sql", "v.sql");

        workspace.File("shell/Shell.pgproj", "<Project");
        server.FilesChanged([(workspace["shell/Shell.pgproj"], FileChange.Changed)]);
        await server.IdleAsync();
        (await server.FindAsync(workspace["shell/Shell.pgproj"], Token))!.Compilation.Paths.Should().Equal(["users.sql"], "what was right before is better than nothing");
        server.Projects.Single(project => project.Name == "Shell").Problem!.ToString().Should().Contain("MSB4025");
    }
}
