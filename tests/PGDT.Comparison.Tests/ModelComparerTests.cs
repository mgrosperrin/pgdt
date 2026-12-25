using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using PGDT.Compilation;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Elements;
using PGDT.Elements.Extensions;
using PGDT.Elements.Schemas;
using PGDT.Elements.Views;
using PGDT.Package;
using PGDT.TestKit.ToyKinds;
using PGDT.Text;

namespace PGDT.Comparison.Tests;

[UnitTest]
public sealed class ModelComparerTests
{
    [Fact]
    public void Elements_are_matched_by_their_id()
    {
        var comparison = Compare(
            "CREATE TABLE app.a (id int, name text NOT NULL); CREATE TABLE app.b (id int); CREATE TABLE app.same (id int)",
            "CREATE TABLE app.same (id int); CREATE TABLE app.c (id int); CREATE TABLE app.a (id int, name text)");

        Describe(comparison).Should().Equal(
            "Alter toy-table:app.a", "Create toy-table:app.b", "Drop toy-table:app.c");
        var child = comparison.Differences[0].Children.Should().ContainSingle().Which;
        child.Difference.Id.ToString().Should().Be("toy-column:app.a.name");
        child.Difference.Properties.Should().ContainSingle().Which.Property.Should().Be(ToyColumnKind.IsNotNull);
        Compare("CREATE TABLE a (id int)", "CREATE TABLE a (id int)").Differences.Should().BeEmpty();
    }

    [Fact]
    public void The_id_of_a_difference_only_depends_on_the_change()
    {
        const string Before = "CREATE TABLE a (id int, x int DEFAULT 1 + 2); CREATE TABLE b (id int)";
        var expected = Ids(Compare("CREATE TABLE a (id bigint, x int DEFAULT 1 + 2); CREATE TABLE c (y int DEFAULT (1)+2, id int)", Before));

        // CI checks these on Linux and on Windows.
        expected.Should().Equal("64ca948aa4af9554", "ef81a812b0afa342", "a7d3881791e563ae");

        // Another order, another layout, and something else that changed.
        Ids(Compare("CREATE TABLE d (id int); CREATE TABLE c (y int DEFAULT 1 + 2, id int); CREATE TABLE a (id bigint, x int DEFAULT 1+2)", Before))
            .Should().HaveCount(4).And.Contain(expected);

        // Another change.
        Ids(Compare("CREATE TABLE a (id text, x int DEFAULT 1 + 2); CREATE TABLE c (id int)", Before)).Intersect(expected).Should().ContainSingle("only b is still dropped");

        static IEnumerable<string> Ids(ModelComparison comparison) => comparison.Differences.Select(item => item.Id);
    }

    [Fact]
    public void A_rename_is_one_difference()
    {
        var comparison = ModelComparer.Compare(
            ToyProject.Kinds, ToyProject.Compile("CREATE TABLE b (id bigint)"), ToyProject.Compile("CREATE TABLE a (id int)"),
            refactorlog: Renames.Log((Toy.Table("public", "a"), Toy.Table("public", "b"))));

        var difference = comparison.Differences.Should().ContainSingle().Which;
        difference.Difference.RenamedFrom.Should().Be(Toy.Table("public", "a"));
        difference.Children.Should().ContainSingle();
        ProductAssemblies.Render(difference.Description).Should().Contain("public.a").And.Contain("public.b");
    }

    [Fact]
    public void What_a_reference_provides_is_not_a_difference()
    {
        var shell = ToyProject.Compile("CREATE TABLE shell.a (id int); CREATE TABLE shell.b (id int); CREATE TABLE shell.c (id int)");
        var source = ProjectCompilation.Create(ToyProject.Kinds, new(), packages: [new("Shell", PackageReferenceMode.External, shell)])
            .WithAddedFile("1.sql", SourceText.From("CREATE TABLE app.t (id int)")).GetResult(TestContext.Current.CancellationToken).Model;

        var comparison = ModelComparer.Compare(
            ToyProject.Kinds, source, ToyProject.Compile("CREATE TABLE app.t (id int); CREATE TABLE shell.a (id int); CREATE TABLE shell.b (id text)"));

        comparison.Differences.Should().BeEmpty();
        comparison.ProvidedByReference.Select(item => ProductAssemblies.Render(item.Description)).Should().Equal(
            "The table shell.a comes from the package Shell.",
            "The table shell.b is not the one of the package Shell.",
            "The table shell.c must come from the package Shell, and the target does not have it.");
        comparison.ProvidedByReference.Select(item => item.Difference?.Children.Length).Should().Equal(null, 1, null);

        // The same when both sides are Packages.
        ModelComparer.Compare(ToyProject.Kinds, source, source).Differences.Should().BeEmpty();

        // The Package of the Target only refers to them. What someone changed is still worth knowing.
        var changed = ModelComparer.Compare(ToyProject.Kinds, ToyProject.Compile("CREATE TABLE app.t (id int); CREATE TABLE shell.a (id int); CREATE TABLE shell.b (id text)"), source);
        changed.Differences.Should().BeEmpty();
        changed.ProvidedByReference.Select(item => ProductAssemblies.Render(item.Description)).Should().Equal(
            "The table shell.a comes from the package Shell.",
            "The table shell.b is not the one of the package Shell.",
            "The table shell.c must come from the package Shell, and the source does not have it.");
        using var report = JsonDocument.Parse(ReportRenderer.ToJson(new ComparisonReport(new MessageCatalog([typeof(ModelComparer).Assembly, typeof(ToyProject).Assembly]), CultureInfo.InvariantCulture, new("a", 18, "1"), new("b", 18, "1"), changed).WriteJson));
        report.RootElement.GetProperty("providedByReference").EnumerateArray().Select(item => item.GetProperty("state").GetString()).Should().Equal("present", "different", "missingFromSource");
    }

    [Fact]
    public void Options_leave_out_elements_and_properties()
    {
        const string Source = "CREATE TABLE a.x (id int); CREATE TABLE a.tmp_1 (id int); CREATE TABLE b.x (id int); CREATE VIEW a.v AS SELECT 1; CREATE TABLE a.same (id int); COMMENT ON TABLE a.same IS 'new'";
        const string Target = "CREATE TABLE a.same (id int); CREATE TABLE b.old (id int)";
        string[] all = ["Alter toy-table:a.same", "Create toy-table:a.tmp_1", "Create toy-table:a.x", "Drop toy-table:b.old", "Create toy-table:b.x", "Create toy-view:a.v"];

        With(options => options).Should().Equal(all);
        With(options => options.With(ComparisonOptions.IncludeSchemas, ["b"])).Should().Equal(all[3..5]);
        With(options => options.With(ComparisonOptions.ExcludeSchemas, ["b"])).Should().Equal([.. all[..3], all[5]]);
        With(options => options.With(ComparisonOptions.ExcludeObjectTypes, ["toy-table"])).Should().Equal(all[5]);
        With(options => options.With(ComparisonOptions.ExcludeObjects, ["a.*", "b.ol?"])).Should().Equal(all[4]);
        With(options => options.With(ComparisonOptions.IgnoreComments, true)).Should().Equal(all[1..]);

        // With or without the quotes that a name needs.
        var target = Build(SchemaKind.IdOf("MyApp"), ExtensionKind.IdOf("uuid-ossp"));
        Describe(ModelComparer.Compare(ElementKinds.All, Model.Empty, target, OptionSet.Default.With(ComparisonOptions.ExcludeObjects, ["MyApp", "\"uuid-*"]))).Should().BeEmpty();

        string[] With(Func<OptionSet, OptionSet> change) => [.. Describe(Compare(Source, Target, change(OptionSet.Default)))];
    }

    [Fact]
    public void What_nobody_can_compare_is_a_warning_and_not_a_difference()
    {
        var comparison = Compare("CREATE TABLE a (x text DEFAULT 'n', y int DEFAULT (1))", "CREATE TABLE a (x text DEFAULT 'n'::text, y int DEFAULT 1)");

        comparison.Differences.Should().BeEmpty();
        comparison.Unverifiable.Should().ContainSingle().Which.Element.ToString().Should().Be("toy-column:public.a.x");
        ProductAssemblies.Render(comparison.Diagnostics).Should().Be(
            "pgdt: warning PGDT5001: PGDT cannot tell whether the default of public.a.x is the same on both sides. Source: 'n'. Target: 'n'::text.\n");

        // It does not hide the others.
        Compare("CREATE TABLE a (x int DEFAULT 'n')", "CREATE TABLE a (x text DEFAULT 'n'::text)").Differences.Should().ContainSingle()
            .Which.Children.Should().ContainSingle().Which.Difference.Properties.Should().ContainSingle().Which.Property.Should().Be(ToyColumnKind.Type);
    }

    [Fact]
    public void What_a_new_database_has_does_not_have_to_be_in_the_project()
    {
        var target = Build(SchemaKind.IdOf("public"), ExtensionKind.IdOf("plpgsql"), ExtensionKind.IdOf("hstore"), SchemaKind.IdOf("old"));

        var comparison = ModelComparer.Compare(ElementKinds.All, Model.Empty, target);

        Describe(comparison).Should().Equal("Drop extension:hstore", "Drop schema:old");
        comparison.Differences[0].Risks.Should().ContainSingle().Which.Kind.Should().Be(RiskKind.DataLoss);
        comparison.Differences[1].Risks.Should().BeEmpty();
        Describe(ModelComparer.Compare(ElementKinds.All, target, Model.Empty)).Should().HaveCount(4);

        // Between two databases, someone dropped them.
        Describe(ModelComparer.Compare(ElementKinds.All, Model.Empty, target, isSourceDatabase: true, isTargetDatabase: true)).Should().HaveCount(4);
    }

    [Theory]
    [InlineData("standard public schema", false, "standard public schema", false, false)]
    [InlineData(null, false, "standard public schema", false, false)]
    [InlineData("standard public schema", true, "standard public schema", false, false)]
    [InlineData(null, true, "standard public schema", false, true)]
    [InlineData("standard public schema", false, null, true, true)]
    [InlineData(null, false, "mine", true, true)]
    public void A_comment_that_nobody_chose_is_the_one_of_postgresql(string? source, bool isSourceOwn, string? target, bool isTargetOwn, bool isDifferent)
    {
        ModelComparer.Compare(ElementKinds.All, Database(source, isSourceOwn), Database(target, isTargetOwn)).Differences.Should().HaveCount(isDifferent ? 1 : 0);

        // The project does not mention the schema.
        ModelComparer.Compare(ElementKinds.All, Database(source, isSourceOwn), Model.Empty, isSourceDatabase: true).Differences.Should().HaveCount(isSourceOwn ? 1 : 0);

        static Model Database(string? comment, bool isOwn)
        {
            var model = new ModelBuilder();
            model.Element(SchemaKind.IdOf("public")).Set(SchemaKind.HasOwnComment, isOwn).Comment = comment;
            return model.Build();
        }
    }

    [Fact]
    public void The_id_of_a_difference_ignores_what_is_not_compared()
    {
        Ids(hasNoData: true).Should().Equal(Ids(hasNoData: false));

        static IEnumerable<string> Ids(bool hasNoData)
        {
            var model = new ModelBuilder();
            model.Element(new(MaterializedViewKind.KindId, new("app", "totals"))).Set(MaterializedViewKind.HasNoData, hasNoData);
            return ModelComparer.Compare(ElementKinds.All, model.Build(), Model.Empty).Differences.Select(item => item.Id);
        }
    }

    [Fact]
    public void What_a_project_does_not_say_is_not_what_a_database_changed()
    {
        var project = Model(ExtensionKind.IdOf("citext"));
        var database = new ModelBuilder();
        database.Element(ExtensionKind.IdOf("citext")).Set(ExtensionKind.Version, "1.6");
        database.Element(ExtensionKind.IdOf("plpgsql"));
        database.Element(SchemaKind.IdOf("public"));
        database.Element(SchemaKind.IdOf("other"));

        Describe(ModelComparer.Compare(ElementKinds.All, database.Build(), project, isSourceDatabase: true)).Should().Equal("Create schema:other");
        Describe(ModelComparer.Compare(ElementKinds.All, database.Build(), project)).Should().HaveCount(4);

        static Model Model(ElementId id)
        {
            var model = new ModelBuilder();
            model.Element(id);
            return model.Build();
        }
    }

    [Fact]
    public void What_an_extension_brings_is_not_a_second_difference()
    {
        var result = ProjectCompilation.Create(ElementKinds.All, new(), [Catalogs.ReferencedExtension.BuiltIn(18, "cube")!, Catalogs.ReferencedExtension.BuiltIn(18, "earthdistance")!])
            .WithAddedFile("1.sql", SourceText.From("CREATE EXTENSION earthdistance CASCADE")).GetResult(TestContext.Current.CancellationToken);
        result.Diagnostics.Should().BeEmpty();

        Describe(ModelComparer.Compare(ElementKinds.All, result.Model, Model.Empty)).Should().Equal("Create extension:earthdistance");
        Describe(ModelComparer.Compare(ElementKinds.All, result.Model, Model.Create(result.Model.Elements.Where(element => element.Id.Name.Name != "cube"), [])))
            .Should().Equal("Create extension:cube");

        // Unless there is more to say about it, or the user does not hear about what brings it.
        var commented = ProjectCompilation.Create(ElementKinds.All, new(), [Catalogs.ReferencedExtension.BuiltIn(18, "cube")!, Catalogs.ReferencedExtension.BuiltIn(18, "earthdistance")!])
            .WithAddedFile("1.sql", SourceText.From("CREATE EXTENSION earthdistance CASCADE; COMMENT ON EXTENSION cube IS 'mine'")).GetResult(TestContext.Current.CancellationToken);
        Describe(ModelComparer.Compare(ElementKinds.All, commented.Model, Model.Empty)).Should().Equal("Create extension:cube", "Create extension:earthdistance");
        Describe(ModelComparer.Compare(ElementKinds.All, result.Model, Model.Empty, OptionSet.Default.With(ComparisonOptions.ExcludeObjects, ["earthdistance"]))).Should().Equal("Create extension:cube");
    }

    [Fact]
    public void Ten_thousand_elements_take_less_than_two_seconds()
    {
        var scripts = Enumerable.Range(0, 10_000).Select(index => string.Create(CultureInfo.InvariantCulture, $"CREATE TABLE app.t{index} (id int, name text DEFAULT 'x' || 'y', total numeric NOT NULL)"));
        var model = ToyProject.Compile(string.Join(";\n", scripts));
        var copy = ModelJson.Deserialize(ModelJson.Serialize(model));

        var clock = Stopwatch.StartNew();
        ModelComparer.Compare(ToyProject.Kinds, model, copy).Differences.Should().BeEmpty();

        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    private static ModelComparison Compare(string source, string target, OptionSet? options = null) =>
        ModelComparer.Compare(ToyProject.Kinds, ToyProject.Compile(source), ToyProject.Compile(target), options);

    private static IEnumerable<string> Describe(ModelComparison comparison) =>
        comparison.Differences.Select(item => $"{item.Difference.Kind} {item.Difference.Id}");

    private static Model Build(params ElementId[] ids) => Model.Create(ids.Select(id => new ElementBuilder(id).Build()), []);
}
