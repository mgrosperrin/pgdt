using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using NJsonSchema;
using PGDT.Core.Options;
using PGDT.Elements;
using PGDT.Templates;

namespace PGDT.Sdk.Tests;

/// <summary>The template catalog, and the templates of <c>dotnet new</c> made from it.</summary>
public partial class TemplateTests(SdkFixture sdk, PostgresFixture postgres)
{
    private static readonly string Folder = Path.Combine(SdkFixture.RepositoryRoot(), "src", "PGDT.Templates", "templates");

    public static TheoryData<string> Ids => [.. Directory.GetDirectories(Folder).Select(folder => Path.GetFileName(folder))];

    [Theory, MemberData(nameof(Ids)), UnitTest]
    public async Task A_template_follows_the_format_of_the_catalog(string id)
    {
        var schema = await JsonSchema.FromFileAsync(Path.Combine(SdkFixture.RepositoryRoot(), "docs", "schemas", "template.schema.json"), TestContext.Current.CancellationToken);
        schema.Validate(File.ReadAllText(Path.Combine(Folder, id, "template.json"))).Should().BeEmpty();

        var template = TemplateCatalog.Read(Folder).Single(template => template.Id == id);
        if (template.Kind is not (Template.ProjectKind or Template.RefactorlogKind))
        {
            ElementKinds.All.Contains(new(template.Kind)).Should().BeTrue($"{template.Kind} is not a kind of element");
        }

        var known = template.Parameters.Select(parameter => parameter.Name).Append("name").Append("sdkVersion");
        var used = template.Files.SelectMany(file => Placeholder().Matches(file.Key + file.Value)).Select(match => match.Groups[1].Value).ToHashSet();
        used.Should().BeSubsetOf(known);
        template.Parameters.Select(parameter => parameter.Name).Should().BeSubsetOf(used);
    }

    [Fact, UnitTest]
    public void A_project_can_have_every_version_of_postgresql()
    {
        var version = TemplateCatalog.Read(Folder).Single(template => template.Kind == Template.ProjectKind).Parameters.Single(parameter => parameter.Name == "postgresVersion");

        version.Choices.Should().Equal(Enumerable.Range(ProjectOptions.MinimumPostgresVersion, ProjectOptions.MaximumPostgresVersion - ProjectOptions.MinimumPostgresVersion + 1)
            .Select(number => number.ToString(CultureInfo.InvariantCulture)));
    }

    [Fact, UnitTest]
    public void Generated_templates_are_the_accepted_ones()
    {
        var output = sdk.CreateDirectory();
        var catalog = TemplateCatalog.Read(Folder);

        // No translation is shipped yet. This one shows where they go.
        var extension = catalog.Single(template => template.Id == "extension");
        var translated = extension with
        {
            Translations = ImmutableSortedDictionary<string, TemplateTexts>.Empty.Add("qps-ploc",
                new("[Éxtension]", null, ImmutableSortedDictionary<string, string>.Empty.Add("schema", "[Schéma]"))),
        };
        DotNetNewGenerator.Write(catalog.Replace(extension, translated), output, "1.2.3");

        Snapshot.Text(AllFiles(output));
    }

    [Fact, UnitTest]
    public void Generated_templates_of_visual_studio_are_the_accepted_ones()
    {
        var output = sdk.CreateDirectory();
        var catalog = TemplateCatalog.Read(Folder);

        // No translation is shipped yet. This one shows where they go.
        var extension = catalog.Single(template => template.Id == "extension");
        var translated = extension with
        {
            Translations = ImmutableSortedDictionary<string, TemplateTexts>.Empty.Add("qps-ploc", new("[Éxtension]", null, ImmutableSortedDictionary<string, string>.Empty)),
        };
        VisualStudioGenerator.Write(catalog.Replace(extension, translated), output, "1.2.3", Path.Combine(output, "Hand.resx"), "{package}", "Extension.Assembly", "Wizard");

        Snapshot.Text(AllFiles(output));
    }

    [Theory, UnitTest]
    [InlineData("customer", "customer")]
    [InlineData("customer_2", "customer_2")]
    [InlineData("2026", "\"2026\"")]
    [InlineData("order", "\"order\"")]
    [InlineData("Customer", "\"Customer\"")]
    [InlineData("a \"b\"", "\"a \"\"b\"\"\"")]
    [InlineData("été", "\"été\"")]
    [InlineData("", "\"\"")]
    public void A_name_has_quotes_when_it_needs_them(string name, string expected) => SqlIdentifier.Quote(name).Should().Be(expected);

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task The_words_that_need_quotes_are_known(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await using var connection = await database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand("SELECT array_agg(word::text) FROM pg_get_keywords() WHERE catcode IN ('R', 'T')", connection);

        var words = (string[])(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;

        words.Should().BeSubsetOf(SqlIdentifier.ReservedWords.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact, BuildTest]
    public async Task A_new_project_with_scripts_of_every_template_is_built()
    {
        var workspace = new Workspace(sdk);
        var directory = workspace.Directory;
        await DotNetAsync("new", "install", sdk.TemplatePackage);

        await NewAsync("pgdt-project", "-n", "Shop", "--postgresVersion", "17");
        await NewAsync("pgdt-schema", "-n", "sales", "-o", "Shop/schemas");
        await NewAsync("pgdt-schema", "-n", "Old Sales", "-o", "Shop/schemas");
        await NewAsync("pgdt-schema", "-o", "Shop/schemas");
        await NewAsync("pgdt-schema", "-n", "order", "-o", "Shop/schemas");
        await NewAsync("pgdt-extension", "-n", "uuid-ossp", "-o", "Shop/extensions", "--schema", "Old Sales");
        await NewAsync("pgdt-enum", "-n", "Order State", "-o", "Shop/types", "--schema", "sales");
        await NewAsync("pgdt-composite-type", "-o", "Shop/types", "--schema", "sales");
        await NewAsync("pgdt-range-type", "-o", "Shop/types", "--schema", "sales");
        await NewAsync("pgdt-domain", "-o", "Shop/types", "--schema", "sales");
        await NewAsync("pgdt-collation", "-o", "Shop/collations", "--schema", "sales");
        await NewAsync("pgdt-policy", "-n", "Own Rows", "-o", "Shop/policies", "--schema", "sales", "--table", "order");
        await NewAsync("pgdt-aggregate", "-o", "Shop/aggregates", "--schema", "sales");
        await NewAsync("pgdt-event-trigger", "-o", "Shop/event-triggers", "--schema", "sales");
        await NewAsync("pgdt-statistics", "-n", "order_owner", "-o", "Shop/statistics", "--schema", "sales", "--table", "order", "--column", "id", "--otherColumn", "owner_name");
        workspace.File("Shop/tables/order.sql", "CREATE TABLE sales.\"order\" (id int, owner_name text);");
        await NewAsync("pgdt-refactorlog", "-n", "2026", "-o", "Shop");
        workspace.File("Shop/Shop.pgproj", File.ReadAllText(workspace["Shop/Shop.pgproj"]).Replace("</Project>", """<ItemGroup><ExtensionReference Include="uuid-ossp" /></ItemGroup></Project>""", StringComparison.Ordinal));

        // In a solution, like any project.
        await DotNetAsync("new", "sln", "-n", "All");
        await DotNetAsync("sln", "add", "Shop");
        await workspace.BuildAsync("All.slnx");

        File.Exists(workspace["Shop/.gitignore"]).Should().BeTrue();
        File.Exists(workspace["Shop/2026.refactorlog.json"]).Should().BeTrue();
        using var package = workspace.Package("Shop/bin/Debug/Shop.pgpac");
        package.Manifest.PostgresVersion.Should().Be(17);
        package.ReadModel().Elements.Select(element => element.Id.ToString()).Should().Equal(
            "aggregate:sales.product(numeric)", "collation:sales.ignore_case", "composite-type:sales.address", "domain:sales.email", "enum:sales.\"Order State\"",
            "event-trigger:watch_changes", "extension:\"uuid-ossp\"", "function:sales.product(numeric, numeric)", "function:sales.watch_changes()", "range-type:sales.price_range", "schema:\"Old Sales\"", "schema:app", "schema:order", "schema:sales", "statistics:sales.order_owner", "table:sales.order");

        Task NewAsync(params string[] arguments) => DotNetAsync(["new", .. arguments]);

        async Task DotNetAsync(params string[] arguments)
        {
            var (exitCode, output) = await sdk.RunAsync(directory, arguments);
            exitCode.Should().Be(0, output);
        }
    }

    private static string AllFiles(string folder) => string.Concat(Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
        .Select(path => (Name: Path.GetRelativePath(folder, path).Replace('\\', '/'), Path: path))
        .OrderBy(file => file.Name, StringComparer.Ordinal)
        .Select(file => $"=== {file.Name}\n{(Path.GetExtension(file.Path) == ".png" ? "(picture)\n" : File.ReadAllText(file.Path))}"));

    [GeneratedRegex(@"\{\{([A-Za-z]+)(?::identifier)?\}\}")]
    private static partial Regex Placeholder();
}
