using PGDT.Catalogs;
using PGDT.Compilation;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Elements.Extensions;
using PGDT.Elements.Schemas;
using PGDT.Elements.Security;
using PGDT.Package;
using PGDT.Text;

namespace PGDT.Elements.Tests;

[UnitTest]
public class SchemaAndExtensionTests
{
    private static readonly string[] Referenced = ["cube", "earthdistance", "pg_trgm"];

    [Fact]
    public void Statements_and_files_can_be_in_any_order()
    {
        string[] scripts =
        [
            "CREATE SCHEMA app AUTHORIZATION alice;",
            "COMMENT ON SCHEMA app IS 'The shop';",
            "CREATE SCHEMA AUTHORIZATION \"Bob\";",
            "CREATE SCHEMA IF NOT EXISTS extensions;",
            "CREATE EXTENSION IF NOT EXISTS earthdistance WITH SCHEMA extensions VERSION '1.2' CASCADE;",
            "CREATE EXTENSION pg_trgm;",
            "COMMENT ON EXTENSION pg_trgm IS 'Similar texts'; COMMENT ON EXTENSION cube IS 'With earthdistance';",
        ];
        var options = new ProjectOptions { Roles = ["alice", "Bob"] };
        var expected = Compile(options, scripts);

        expected.Diagnostics.Should().BeEmpty();
        Snapshot.Json(System.Text.Encoding.UTF8.GetString(ModelJson.Serialize(expected.Model)));
        var random = new Random(1);
        for (var round = 0; round < 10; round++)
        {
            random.Shuffle(scripts);
            Compile(options, scripts).Model.Should().Be(expected.Model);
            Compile(options, string.Join('\n', scripts)).Model.Should().Be(expected.Model);
        }
    }

    [Theory]
    [InlineData("CREATE SCHEMA a; CREATE SCHEMA IF NOT EXISTS \"a\";", "1.sql(1,46): PGDT2002(element: a, place: 1.sql(1,15))")]
    [InlineData("CREATE SCHEMA a CREATE TABLE t (x int);", "1.sql(1,1): PGDT1017()")]
    [InlineData("CREATE SCHEMA a AUTHORIZATION current_user;", "1.sql(1,31): PGDT1018(role: CURRENT_USER)")]
    [InlineData("CREATE SCHEMA AUTHORIZATION SESSION_USER;", "1.sql(1,29): PGDT1018(role: SESSION_USER)")]
    [InlineData("CREATE SCHEMA pg_app;", "1.sql(1,15): PGDT2007(schema: pg_app)")]
    [InlineData("CREATE SCHEMA information_schema;", "1.sql(1,15): PGDT2007(schema: information_schema)")]
    [InlineData("CREATE SCHEMA a; COMMENT ON SCHEMA a IS 'x'; COMMENT ON SCHEMA a IS NULL;", "1.sql(1,64): PGDT2004(property: property.comment(), element: a)")]
    [InlineData("CREATE EXTENSION plpgsql SCHEMA nowhere CASCADE;", "1.sql(1,18): PGDT2005(schema: nowhere)")]
    [InlineData("CREATE EXTENSION earthdistance SCHEMA nowhere CASCADE;", "1.sql(1,18): PGDT2005(schema: nowhere)")]
    [InlineData("COMMENT ON SCHEMA a IS 'b';", "1.sql(1,19): PGDT2003(element: a)")]
    [InlineData("COMMENT ON SCHEMA public IS 'b';", "1.sql(1,19): PGDT2003(element: public)")]
    [InlineData("CREATE EXTENSION hstore;", "1.sql(1,18): PGDT3001(extension: hstore)")]
    [InlineData("CREATE EXTENSION pg_trgm SCHEMA a;", "1.sql(1,18): PGDT2005(schema: a)")]
    [InlineData("CREATE SCHEMA a; CREATE EXTENSION pg_trgm SCHEMA a SCHEMA public;", "1.sql(1,52): PGDT1019(option: SCHEMA)")]
    [InlineData("CREATE EXTENSION pg_trgm VERSION '9.9';", "1.sql(1,18): PGDT3002(extension: pg_trgm, known: 1.6, version: 9.9)")]
    [InlineData("CREATE EXTENSION earthdistance;", "1.sql(1,18): PGDT3003(extension: earthdistance, required: cube)")]
    [InlineData("CREATE EXTENSION plpgsql SCHEMA public;", "1.sql(1,18): PGDT3004(extension: plpgsql, schema: pg_catalog)")]
    [InlineData("CREATE EXTENSION plpgsql SCHEMA public CASCADE;", "")]
    [InlineData("CREATE EXTENSION IF NOT EXISTS plpgsql WITH SCHEMA pg_catalog; COMMENT ON EXTENSION plpgsql IS NULL;", "")]
    [InlineData("CREATE SCHEMA public; COMMENT ON SCHEMA public IS 'b';", "")]
    public void What_is_wrong_is_reported_where_it_is(string script, string expected) =>
        string.Join('\n', Compile(script).Diagnostics.Select(diagnostic => $"{diagnostic.Location}: {diagnostic.Message}")).Should().Be(expected);

    [Fact]
    public void An_extension_is_installed_where_postgresql_would()
    {
        var model = Compile(new ProjectOptions { SearchPath = ["app", "public"] }, "CREATE SCHEMA app", "CREATE EXTENSION pg_trgm", "CREATE EXTENSION plpgsql").Model;

        model.Find(ExtensionKind.IdOf("pg_trgm"))!.Get(ExtensionKind.Schema).Should().Be(SchemaKind.IdOf("app"));
        model.Find(ExtensionKind.IdOf("plpgsql"))!.Get(ExtensionKind.Schema).Should().Be(SchemaKind.IdOf("pg_catalog"));
        model.Dependencies.DependenciesOf(ExtensionKind.IdOf("pg_trgm")).Should().ContainSingle().Which.DependsOn.Should().Be(SchemaKind.IdOf("app"));
    }

    [Fact]
    public void Cascade_installs_what_the_project_does_not_define()
    {
        var result = Compile("CREATE EXTENSION earthdistance CASCADE");

        var cube = result.Model.Find(ExtensionKind.IdOf("cube"))!;
        cube.ImpliedBy.Should().Be(ExtensionKind.IdOf("earthdistance"));
        cube.IsDeployed.Should().BeFalse();
        result.CreationOrder.Order.Select(id => id.ToDisplay()).Should().Equal("earthdistance", "cube");

        result = Compile("CREATE EXTENSION earthdistance CASCADE; CREATE EXTENSION cube SCHEMA public");
        result.Model.Find(ExtensionKind.IdOf("cube"))!.IsDeployed.Should().BeTrue();
        result.CreationOrder.Order.Select(id => id.ToDisplay()).Should().Equal("cube", "earthdistance");
    }

    [Fact]
    public void The_objects_of_extensions_follow_their_schema()
    {
        ReferencedExtension[] extensions = [ReferencedExtension.BuiltIn(18, "cube")!, ReferencedExtension.BuiltIn(18, "earthdistance")!];
        var kind = new ExtensionKind();
        var model = Compile("CREATE SCHEMA one; CREATE SCHEMA two; CREATE EXTENSION cube SCHEMA one; CREATE EXTENSION earthdistance SCHEMA two").Model;
        var services = Core.Kinds.KindServices.None.With(new ReferencedExtensions(18, extensions));

        var catalog = new CompositeCatalog([.. kind.GetCatalogs([.. model.OfKind(ExtensionKind.KindId)], new(), services)]);

        catalog.FindTypes(new("one", "cube")).IsFound.Should().BeTrue();
        catalog.FindTypes(new("two", "earth")).Items.Should().ContainSingle().Which.Base.Should().Be(new QualifiedName("one", "cube"));
        catalog.FindTypes(new("two", "cube")).IsAbsent.Should().BeTrue();

        // Without a pack, nobody can say that a name is wrong.
        new CompositeCatalog([.. kind.GetCatalogs([Compile("CREATE EXTENSION hstore").Model.Elements.Single()], new(), services)])
            .FindTypes(new("public", "hstore")).Should().BeEquivalentTo(new { IsFound = false, IsAbsent = false });
    }

    [Fact]
    public void What_a_cascade_needs_comes_first()
    {
        var compilation = ProjectCompilation.Create(
            ElementKinds.All, new() { Roles = ["bob"] }, [Pack("a", "\"requires\":[\"b\"]"), Pack("b", "\"fixedSchema\":\"zz\",\"requires\":[\"c\"]"), Pack("c", "\"requires\":[]")]);

        // PostgreSQL would create c and zz with a, so what the project says about them must run before.
        var result = compilation.WithAddedFile("1.sql", SourceText.From("CREATE EXTENSION a CASCADE; CREATE EXTENSION c; CREATE SCHEMA zz AUTHORIZATION bob"))
            .GetResult(TestContext.Current.CancellationToken);

        result.Diagnostics.Should().BeEmpty();
        result.CreationOrder.Order.Select(id => id.ToString()).Should().Equal("extension:c", "schema:zz", "extension:a", "extension:b");
    }

    [Theory]
    [InlineData("a:p,r p:q d:q,r r: q:", "a d", "a>p a>r p>q", "a d")]
    [InlineData("a:p p:q d:q,p q:", "a d", "a>p p>q", "a d")]
    [InlineData("a:x,d d:x x:", "a d", "d>x", "d a")]
    [InlineData("a:x,p p:d d:x x:", "a d", "a>p d>x", "d a")]
    public void An_extension_belongs_to_the_first_cascade_that_installs_it(string packs, string created, string implied, string order)
    {
        var extensions = packs.Split(' ').Select(pack => pack.Split(':')).Select(pack => Pack(pack[0],
            $"\"requires\":[{string.Join(',', pack[1].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(name => $"\"{name}\""))}]"));
        var script = string.Concat(created.Split(' ').Select(name => $"CREATE EXTENSION {name} CASCADE;"));

        var result = ProjectCompilation.Create(ElementKinds.All, new(), extensions).WithAddedFile("1.sql", SourceText.From(script))
            .GetResult(TestContext.Current.CancellationToken);

        result.Diagnostics.Should().BeEmpty();
        string.Join(' ', result.Model.Elements.Where(element => element.ImpliedBy is not null)
            .Select(element => $"{element.ImpliedBy!.Name}>{element.Id.Name}").Order(StringComparer.Ordinal)).Should().Be(implied);
        string.Join(' ', result.CreationOrder.Order.Where(id => result.Model.Find(id)!.IsDeployed).Select(id => id.Name)).Should().Be(order);
    }

    [Fact]
    public void An_extension_of_a_package_brings_its_objects()
    {
        var shell = new ReferencedPackage("Shell", PackageReferenceMode.External, Compile("CREATE SCHEMA ext; CREATE EXTENSION cube SCHEMA ext").Model);
        var compilation = ProjectCompilation.Create(ElementKinds.All, new(), Referenced.Select(name => ReferencedExtension.BuiltIn(18, name)!), [shell]);

        var result = compilation.WithAddedFile("1.sql", SourceText.From("CREATE EXTENSION earthdistance SCHEMA ext")).GetResult(TestContext.Current.CancellationToken);

        result.Diagnostics.Should().BeEmpty();
        result.Model.Elements.Where(element => element.IsDeployed).Select(element => element.Id.Name.Name).Should().Equal("earthdistance");
        result.Model.Dependencies.DependenciesOf(result.Model.Elements[1].Id).Select(dependency => dependency.DependsOn.ToString())
            .Should().Equal("extension:cube", "schema:ext");
        result.Resolved.Provided.Services.Get<ICatalog>().FindTypes(new("ext", "cube")).IsFound.Should().BeTrue();
        compilation.WithAddedFile("1.sql", SourceText.From("CREATE SCHEMA ext")).GetResult(TestContext.Current.CancellationToken)
            .Diagnostics.Should().ContainSingle().Which.Message.ToString().Should().Be("PGDT3008(package: Shell, element: ext)");
    }

    [Fact]
    public void An_incremental_result_is_the_one_of_a_new_project()
    {
        string[] texts =
        [
            "CREATE SCHEMA a; CREATE EXTENSION cube SCHEMA a",
            "CREATE EXTENSION earthdistance CASCADE",
            "CREATE EXTENSION earthdistance SCHEMA a CASCADE; COMMENT ON EXTENSION cube IS 'c'",
            "CREATE EXTENSION cube; CREATE SCHEMA b AUTHORIZATION c",
            "CREATE EXTENSION topology; COMMENT ON SCHEMA topology IS 'd'",
            "CREATE SCHEMA topology; CREATE SCHEMA a",
            "CREATE EXTENSION hstore SCHEMA b",
            "\n\nCREATE EXTENSION earthdistance CASCADE",
            "COMMENT ON SCHEMA a IS NULL; COMMENT ON SCHEMA b IS 'e'",
            "",
        ];
        var token = TestContext.Current.CancellationToken;
        ReferencedExtension[] extensions = [.. Referenced.Select(name => ReferencedExtension.BuiltIn(18, name)!), Pack("topology", "\"fixedSchema\":\"topology\"")];
        var empty = ProjectCompilation.Create(ElementKinds.All, new(), extensions);
        Parallel.For(0, 40, seed =>
        {
            var random = new Random(seed);
            var compilation = empty;
            for (var step = 0; step < 30; step++)
            {
                var path = $"{random.Next(4)}.sql";
                var text = SourceText.From(texts[random.Next(texts.Length)]);
                compilation = compilation.GetText(path) is null ? compilation.WithAddedFile(path, text) : compilation.WithChangedFile(path, text);

                var actual = compilation.GetResult(token);
                var expected = empty.WithAddedFiles(compilation.Paths.Select(name => KeyValuePair.Create(name, compilation.GetText(name)!))).GetResult(token);

                actual.Diagnostics.Should().Equal(expected.Diagnostics);
                ModelJson.Serialize(actual.Model).Should().Equal(ModelJson.Serialize(expected.Model));
                actual.CreationOrder.Order.Should().Equal(expected.CreationOrder.Order);
                Provided(actual).Should().Be(Provided(expected));
            }
        });

        // No kind looks for these names yet, but the next ones will.
        static string Provided(CompilationResult result) => string.Join(' ',
            from schema in "a b public topology".Split(' ')
            from type in "cube earth hstore".Split(' ')
            where result.Resolved.Provided.Services.Get<ICatalog>().FindTypes(new(schema, type)).IsFound
            select $"{schema}.{type}");
    }

    [Fact]
    public void An_extension_can_create_its_schema()
    {
        var compilation = ProjectCompilation.Create(ElementKinds.All, new(), [Pack("topology", "\"fixedSchema\":\"topology\"")]);

        var result = compilation.WithAddedFile("1.sql", SourceText.From("CREATE EXTENSION topology")).GetResult(TestContext.Current.CancellationToken);
        result.Diagnostics.Should().BeEmpty();
        result.Model.Find(SchemaKind.IdOf("topology"))!.ImpliedBy.Should().Be(ExtensionKind.IdOf("topology"));

        result = compilation.WithAddedFile("1.sql", SourceText.From("CREATE EXTENSION topology; CREATE SCHEMA topology")).GetResult(TestContext.Current.CancellationToken);
        result.Diagnostics.Should().BeEmpty();
        result.CreationOrder.Order.Select(id => id.ToString()).Should().Equal("schema:topology", "extension:topology");
    }

    [Fact]
    public void An_owner_that_nobody_wrote_is_not_compared()
    {
        Compile("CREATE SCHEMA a").Model.Elements.Single().Get(OwnerFacet.Owner).Should().BeNull();
        OwnerFacet.Owner.Absence.Should().Be(PropertyAbsence.Unmanaged);
    }

    [Fact]
    public void Diagnostics_keep_their_arguments_in_another_language()
    {
        var text = ProductAssemblies.Render(Compile("CREATE EXTENSION pg_trgm VERSION '9.9' SCHEMA nowhere; CREATE SCHEMA pg_a").Diagnostics, PseudoLocale.Culture);

        text.Should().ContainAll("9.9", "1.6", "nowhere", "pg_a", "PGDT2005: [", "PGDT2007: [", "PGDT3002: [").And.NotContain("schema ");
    }

    [Fact]
    public void An_extension_that_another_one_installs_can_be_in_several_merged_packages()
    {
        const string Cascade = "CREATE EXTENSION earthdistance CASCADE";
        var expected = Compile("CREATE EXTENSION cube", Cascade).Model;

        // In the project, in another package, or installed there in the same way.
        Merge("CREATE EXTENSION cube", Cascade).Should().Be(expected);
        Merge("", "CREATE EXTENSION cube", Cascade).Should().Be(expected);
        Merge("", Cascade, "CREATE EXTENSION cube").Should().Be(expected);
        Merge(Cascade, "CREATE EXTENSION cube").Should().Be(expected);

        // Then the project creates it first.
        var twice = Merge("", Cascade, Cascade);
        twice.Dependencies.Should().Be(expected.Dependencies);
        twice.Elements.Should().OnlyContain(element => element.IsDeployed);
        Merge(Cascade, Cascade.Replace("earthdistance", "cube", StringComparison.Ordinal)).Dependencies.Should().Be(expected.Dependencies);

        static Model Merge(string script, params string[] packages)
        {
            var result = ProjectCompilation.Create(ElementKinds.All, new(), Referenced.Select(name => ReferencedExtension.BuiltIn(18, name)!),
                    packages.Select((package, index) => new ReferencedPackage($"P{index}", PackageReferenceMode.Merge, Compile(package).Model)))
                .WithAddedFile("1.sql", SourceText.From(script)).GetResult(TestContext.Current.CancellationToken);
            result.Diagnostics.Should().BeEmpty();
            return result.Model;
        }
    }

    [Fact]
    public void What_an_extension_brings_can_come_from_somewhere_else()
    {
        ReferencedExtension[] extensions = [Pack("gis", "\"requires\":[]"), Pack("topo", "\"fixedSchema\":\"topology\",\"requires\":[\"gis\"]")];
        const string Cascade = "CREATE EXTENSION topo SCHEMA topology CASCADE";
        var expected = Run("CREATE SCHEMA topology; CREATE EXTENSION gis SCHEMA topology; CREATE EXTENSION topo SCHEMA topology CASCADE");

        // The schema first, which gis needs, then gis, which topo needs.
        var package = Run(Cascade);
        var merged = Run("", (PackageReferenceMode.Merge, package));
        merged.Dependencies.Should().Be(expected.Dependencies);
        merged.CreationOrder().Order.Select(id => id.ToString()).Should().Equal("schema:topology", "extension:gis", "extension:topo");
        Run("CREATE SCHEMA topology", (PackageReferenceMode.Merge, package)).Dependencies.Should().Be(expected.Dependencies);

        // What was merged once can be merged again, with a package that writes a part of it.
        var part = Run("CREATE SCHEMA topology; CREATE EXTENSION gis SCHEMA topology");
        Run("", (PackageReferenceMode.Merge, merged), (PackageReferenceMode.Merge, part)).Dependencies.Should().Be(expected.Dependencies);
        Run("", (PackageReferenceMode.Merge, part), (PackageReferenceMode.Merge, package)).Dependencies.Should().Be(expected.Dependencies);

        // Someone else deploys it.
        foreach (var result in new[] { Run("", (PackageReferenceMode.External, part), (PackageReferenceMode.Merge, package)), Run("", (PackageReferenceMode.Merge, package), (PackageReferenceMode.External, part)) })
        {
            result.Elements.Where(element => element.IsDeployed).Select(element => element.Id.ToString()).Should().Equal("extension:topo");
            result.Dependencies.Should().Be(expected.Dependencies);
        }

        Model Run(string script, params (PackageReferenceMode Mode, Model Model)[] packages)
        {
            var result = ProjectCompilation.Create(ElementKinds.All, new(), extensions, packages.Select((package, index) => new ReferencedPackage($"P{index}", package.Mode, package.Model)))
                .WithAddedFile("1.sql", SourceText.From(script)).GetResult(TestContext.Current.CancellationToken);
            result.Diagnostics.Should().BeEmpty();
            return result.Model;
        }
    }

    private static ReferencedExtension Pack(string name, string more) => ReferencedExtension.Read(System.Text.Encoding.UTF8.GetBytes(
        $$"""{ "formatVersion": 1, "content": { "info": { "postgresVersion": 18, "serverVersion": "18.0", "extension": "{{name}}", "extensionVersion": "1.0", {{more}} } } }"""));

    internal static CompilationResult Compile(params string[] scripts) => Compile(new(), scripts);

    /// <summary>With a few extensions referenced, but not hstore.</summary>
    internal static CompilationResult Compile(ProjectOptions options, params string[] scripts) => ProjectCompilation
        .Create(ElementKinds.All, options, Referenced.Select(name => ReferencedExtension.BuiltIn(options.PostgresVersion, name)!))
        .WithAddedFiles(scripts.Select((script, index) =>
            KeyValuePair.Create(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{index + 1}.sql"), SourceText.From(script))))
        .GetResult(TestContext.Current.CancellationToken);
}
