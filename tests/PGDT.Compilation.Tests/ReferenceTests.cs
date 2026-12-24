using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Package;
using PGDT.TestKit.ToyKinds;
using PGDT.Text;

namespace PGDT.Compilation.Tests;

/// <summary>Projects that use the elements of other Packages.</summary>
[UnitTest]
public class ReferenceTests
{
    private const string Shell = """
        CREATE TABLE customer (id serial NOT NULL);
        CREATE FUNCTION touch() RETURNS trigger LANGUAGE sql AS '';
        CREATE VIEW names AS SELECT * FROM customer;
        """;

    private static readonly ProjectOptions ShellOptions = new() { SearchPath = ["shell"] };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void An_external_element_can_be_used_and_is_not_deployed()
    {
        var shell = Package("Shell", PackageReferenceMode.External, Shell);

        var result = Compile([shell], "CREATE TABLE orders (id int, customer int REFERENCES shell.customer); CREATE VIEW v AS SELECT * FROM shell.names");

        result.Diagnostics.Should().BeEmpty();
        var provided = result.Model.Elements.Where(element => element.Provider is not null).ToList();
        provided.Should().OnlyContain(element => element.Provider == new ElementProvider(ElementProviderKind.Reference, "Shell") && !element.IsDeployed);
        provided.Select(element => element.Id).Should().Equal(shell.Model.Elements.Select(element => element.Id));
        result.Model.Elements.Where(element => element.IsDeployed).Select(element => element.Id.Name.ToString()).Should().Equal("public.orders", "public.v");

        // The dependencies on it stay, because a deployment checks that it exists; its own ones too.
        Needs(result.Model, "public.v").Should().Equal("shell.names");
        Needs(result.Model, "shell.names").Should().Equal("shell.customer");
    }

    [Fact]
    public void A_merged_element_is_like_one_of_the_project()
    {
        var shell = Package("Shell", PackageReferenceMode.Merge, Shell);

        var merged = Compile([shell], """
            CREATE VIEW v AS SELECT * FROM shell.names;
            COMMENT ON TABLE shell.customer IS 'c';
            CREATE TRIGGER t AFTER INSERT ON shell.customer EXECUTE FUNCTION shell.touch();
            """);

        merged.Diagnostics.Should().BeEmpty();
        var expected = ToyProject.Start(new() { SearchPath = ["public", "shell"] }, """
            CREATE TABLE shell.customer (id serial NOT NULL);
            CREATE FUNCTION shell.touch() RETURNS trigger LANGUAGE sql AS '';
            CREATE VIEW shell.names AS SELECT * FROM customer;
            CREATE VIEW v AS SELECT * FROM shell.names;
            COMMENT ON TABLE shell.customer IS 'c';
            CREATE TRIGGER t AFTER INSERT ON shell.customer EXECUTE FUNCTION shell.touch();
            """).GetResult(Token);
        expected.Diagnostics.Should().BeEmpty();
        merged.Model.Should().Be(expected.Model);
        merged.CreationOrder.Order.Should().Equal(expected.CreationOrder.Order);
    }

    [Theory]
    [InlineData(PackageReferenceMode.External, "CREATE TABLE shell.customer (x int)", "PGDT3008(package: Shell, element: shell.customer)")]
    [InlineData(PackageReferenceMode.Merge, "CREATE VIEW shell.customer AS SELECT 1", "PGDT3008(package: Shell, element: shell.customer)")]
    [InlineData(PackageReferenceMode.External, "COMMENT ON TABLE shell.customer IS 'c'", "PGDT3010(element: shell.customer, package: Shell)")]
    [InlineData(PackageReferenceMode.External, "COMMENT ON COLUMN shell.customer.id IS 'c'", "PGDT3010(element: shell.customer.id, package: Shell)")]
    [InlineData(PackageReferenceMode.External, "CREATE TRIGGER t AFTER INSERT ON shell.customer EXECUTE FUNCTION shell.touch()", "PGDT3010(element: shell.customer, package: Shell)")]
    [InlineData(PackageReferenceMode.External, "CREATE VIEW v AS SELECT * FROM nowhere", null)]
    public void What_a_project_cannot_do_with_a_package_is_reported(PackageReferenceMode mode, string script, string? expected)
    {
        var result = Compile([Package("Shell", mode, Shell)], script);

        var message = result.Diagnostics.Should().ContainSingle().Which.Message.ToString();
        if (expected is not null)
        {
            message.Should().Be(expected);
        }
    }

    [Fact]
    public void Only_the_packages_that_the_project_references_are_visible()
    {
        var shell = Package("Shell", PackageReferenceMode.External, Shell);
        var plugin = PackageOf("Plugin", Compile([shell], "CREATE VIEW plugin.v AS SELECT * FROM shell.names"));

        var external = Compile([new("Plugin", PackageReferenceMode.External, plugin)], "CREATE VIEW w AS SELECT * FROM plugin.v");
        external.Diagnostics.Should().BeEmpty();
        external.Model.Elements.Select(element => element.Id.Name.ToString()).Should().Equal("plugin.v", "public.w");
        external.Model.Dependencies.Dependencies.Should().OnlyContain(dependency => external.Model.Find(dependency.DependsOn) != null);

        // Who deploys the plugin must know what it needs.
        var alone = Compile([new("Plugin", PackageReferenceMode.Merge, plugin)]);
        alone.Diagnostics.Select(diagnostic => diagnostic.Message.ToString()).Should().Equal("PGDT3012(package: Plugin, element: shell.names, provider: Shell)");

        var composition = Compile([new("Plugin", PackageReferenceMode.Merge, plugin), shell with { Mode = PackageReferenceMode.Merge }]);
        composition.Diagnostics.Should().BeEmpty();
        composition.Model.Elements.Should().OnlyContain(element => element.Provider == null);
        Needs(composition.Model, "plugin.v").Should().Equal("shell.names");
    }

    [Fact]
    public void Two_packages_cannot_have_the_same_element()
    {
        var result = Compile(
            [Package("B", PackageReferenceMode.Merge, "CREATE TABLE t (x int)"), Package("A", PackageReferenceMode.External, "CREATE VIEW t AS SELECT 1; CREATE TABLE u (x int)")]);

        result.Diagnostics.Select(diagnostic => diagnostic.Message.ToString()).Should().Equal("PGDT3009(first: A, second: B, element: shell.t)");
    }

    [Fact]
    public void Two_packages_that_merged_the_same_one_can_be_merged()
    {
        var shell = Package("Shell", PackageReferenceMode.Merge, Shell);
        var first = PackageOf("First", Compile([shell], "CREATE VIEW plugin.v AS SELECT * FROM shell.names"));
        var second = PackageOf("Second", Compile([shell], "CREATE VIEW plugin.w AS SELECT * FROM shell.names"));

        var all = Compile([Merged("First", first), Merged("Second", second), shell]);
        all.Diagnostics.Should().BeEmpty();
        all.Model.Should().Be(Compile([shell], "CREATE VIEW plugin.v AS SELECT * FROM shell.names; CREATE VIEW plugin.w AS SELECT * FROM shell.names").Model);

        // Not when another project deploys it, nor when one of them has changed it.
        Messages(Compile([Merged("First", first), shell with { Mode = PackageReferenceMode.External }])).Should().Contain("PGDT3009(first: First, second: Shell, element: shell.customer)");
        var changed = PackageOf("Second", Compile([shell], "COMMENT ON TABLE shell.customer IS 'c'"));
        Messages(Compile([Merged("First", first), Merged("Second", changed)])).Should().Equal("PGDT3009(first: First, second: Second, element: shell.customer)");

        static ReferencedPackage Merged(string name, Model model) => new(name, PackageReferenceMode.Merge, model);
        static IEnumerable<string> Messages(CompilationResult result) => result.Diagnostics.Select(diagnostic => diagnostic.Message.ToString());
    }

    [Fact]
    public void The_same_text_can_mean_two_things()
    {
        const string View = "CREATE VIEW x.v AS SELECT * FROM t";

        var result = Compile([Package("A", PackageReferenceMode.Merge, "CREATE TABLE t (id int);" + View), Package("B", PackageReferenceMode.Merge, "CREATE TABLE t (id int);" + View, new() { SearchPath = ["other"] })]);

        result.Diagnostics.Select(diagnostic => diagnostic.Message.ToString()).Should().Equal("PGDT3009(first: A, second: B, element: x.v)");
    }

    [Fact]
    public void A_name_that_a_package_uses_is_not_given_again()
    {
        var names = Compile([Package("Shell", PackageReferenceMode.External, "CREATE TABLE public.t_a_seq (x int)")], "CREATE TABLE t (a serial)")
            .Model.Elements.Select(element => element.Id.Name.ToString());

        names.Should().Equal(Compile([], "CREATE TABLE public.t_a_seq (x int)", "CREATE TABLE t (a serial)").Model.Elements.Select(element => element.Id.Name.ToString()));
    }

    [Fact]
    public void An_edit_does_not_resolve_a_package_again()
    {
        ReferencedPackage[] packages = [Package("Shell", PackageReferenceMode.Merge, Shell), Package("Other", PackageReferenceMode.External, "CREATE TABLE other (x int)")];
        var first = Start(packages, "CREATE VIEW v AS SELECT * FROM shell.names", "COMMENT ON TABLE shell.customer IS 'c'");
        _ = first.GetResult(Token);

        var next = first.WithChangedFile("2.sql", SourceText.From("COMMENT ON TABLE shell.customer IS 'd'"));

        next.GetResult(Token).Resolved.NewCount.Should().Be(1, "only the table changed");
        next.GetResult(Token).Model.Should().Be(Compile(packages, "CREATE VIEW v AS SELECT * FROM shell.names", "COMMENT ON TABLE shell.customer IS 'd'").Model);
    }

    private static ReferencedPackage Package(string name, PackageReferenceMode mode, string script, ProjectOptions? options = null)
    {
        var result = ToyProject.Start(options ?? ShellOptions, script).GetResult(Token);
        result.Diagnostics.Should().BeEmpty();
        return new(name, mode, PackageOf(name, result));
    }

    /// <summary>The Model as another project gets it.</summary>
    private static Model PackageOf(string name, CompilationResult result)
    {
        var bytes = PackageWriter.Write(new() { Name = name, Version = "1.0.0", PostgresVersion = 18, SearchPath = ["shell"], Model = result.Model });
        using var reader = PackageReader.Open(new MemoryStream(bytes));
        return reader.ReadModel();
    }

    private static CompilationResult Compile(ReferencedPackage[] packages, params string[] scripts) => Start(packages, scripts).GetResult(Token);

    private static ProjectCompilation Start(ReferencedPackage[] packages, params string[] scripts) =>
        ProjectCompilation.Create(ToyProject.Kinds, new(), packages: packages)
            .WithAddedFiles(scripts.Index().Select(script => KeyValuePair.Create($"{script.Index + 1}.sql", SourceText.From(script.Item))));

    private static IEnumerable<string> Needs(Model model, string name) => model.Dependencies.Dependencies
        .Where(dependency => dependency.Dependent.Name.ToString() == name).Select(dependency => dependency.DependsOn.Name.ToString()).Distinct();
}
