using PGDT.Catalogs;
using PGDT.Comparison;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Elements;
using PGDT.Elements.Schemas;
using PGDT.Text;

namespace PGDT.Deployment.Tests;

/// <summary>The SQL of the real element kinds. The convergence tests prove that it works.</summary>
[UnitTest]
public sealed class ElementKindScriptTests
{
    [Fact]
    public void Schemas()
    {
        Snapshot.Sql(Script(
            """
            CREATE SCHEMA app; COMMENT ON SCHEMA app IS E'It''s\nnew';
            CREATE SCHEMA "Odd ""one"" name" AUTHORIZATION "app owner";
            CREATE SCHEMA renamed;
            """,
            "CREATE SCHEMA app; CREATE SCHEMA previous; CREATE SCHEMA old; COMMENT ON SCHEMA old IS 'x'",
            (SchemaKind.IdOf("previous"), SchemaKind.IdOf("renamed"))));
    }

    [Fact]
    public void Extensions()
    {
        Snapshot.Sql(Script(
            """
            CREATE SCHEMA two;
            CREATE EXTENSION citext SCHEMA two;
            CREATE EXTENSION earthdistance CASCADE;
            CREATE EXTENSION hstore VERSION '1.8'; COMMENT ON EXTENSION hstore IS 'Pairs';
            """,
            "CREATE EXTENSION citext; CREATE EXTENSION hstore VERSION '1.7'; CREATE EXTENSION pg_trgm"));
    }

    private static string Script(string source, string target, params (ElementId From, ElementId To)[] renames)
    {
        var options = OptionSet.Default.With(DeploymentOptions.DropObjectsNotInSource, true);
        var plan = DeploymentPlanner.Plan(
            ElementKinds.All, ModelComparer.Compare(ElementKinds.All, Compile(source), Compile(target), options, renames.Select(rename => KeyValuePair.Create(rename.From, rename.To))), 18);
        var diagnostics = new DiagnosticBag();
        var script = DeploymentScript.Create(plan, new("1.0.0", new("Shop", 18, "1.0.0"), new("db", 18)), ProductAssemblies.Messages, diagnostics);
        plan.HasErrors.Should().BeFalse(ProductAssemblies.Render(plan.Diagnostics));
        return script!.ToString();
    }

    private static Model Compile(string script)
    {
        var extensions = CatalogPacks.Extensions(18).Where(name => name != CatalogPacks.DefaultExtension).Select(name => ReferencedExtension.BuiltIn(18, name)!);
        return ProjectCompilation.Create(ElementKinds.All, new ProjectOptions { PostgresVersion = 18 }, extensions)
            .WithAddedFiles([KeyValuePair.Create("a.sql", SourceText.From(script))]).GetResult(TestContext.Current.CancellationToken).Model;
    }
}
