using PGDT.Compilation;
using PGDT.Elements;
using PGDT.Import;
using PGDT.Text;

namespace PGDT.Sdk.Tests;

/// <summary>What <c>pgdt import</c> writes, in a real build.</summary>
public class ImportTests(SdkFixture sdk)
{
    [Fact, BuildTest]
    public async Task An_imported_project_builds()
    {
        var token = TestContext.Current.CancellationToken;
        const string Sql = """
            CREATE SCHEMA "my app"; CREATE EXTENSION hstore; CREATE SCHEMA ext; CREATE EXTENSION citext SCHEMA ext;
            CREATE TABLE "my app"."50%$(x)" (id serial PRIMARY KEY, tags hstore, name ext.citext);
            ALTER TABLE "my app"."50%$(x)" OWNER TO "Sales & Co's";
            """;
        var project = ProjectCompilation.Create(ElementKinds.All, new() { PostgresVersion = 18, Roles = ["Sales & Co's"] }, [Catalogs.ReferencedExtension.BuiltIn(18, "hstore")!, Catalogs.ReferencedExtension.BuiltIn(18, "citext")!])
            .WithAddedFile("a.sql", SourceText.From(Sql)).GetResult(token);
        project.HasErrors.Should().BeFalse();

        var imported = ProjectWriter.Write(project.Model, new("Shop", 18, sdk.Version));

        var workspace = imported.Scripts.Aggregate(new Workspace(sdk).File(imported.ProjectFile, imported.ProjectText), (workspace, script) => workspace.File(script.Key, script.Value));
        await workspace.BuildAsync(imported.ProjectFile);
        workspace.Package("bin/Debug/Shop.pgpac").ReadModel().Should().Be(project.Model);
    }
}
