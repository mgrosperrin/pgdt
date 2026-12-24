using System.Text;
using System.Text.Json.Nodes;
using NJsonSchema;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Options;
using PGDT.Elements;

namespace PGDT.Deployment.Tests;

[UnitTest]
public sealed class PublishProfileTests
{
    private static readonly OptionRegistry Options = new([typeof(DeploymentOptions).Assembly, typeof(ComparisonOptions).Assembly, typeof(ElementKinds).Assembly]);

    private const string Everything = """
        {
          // For the staging server.
          "$schema": "https://raw.githubusercontent.com/mgrosperrin/pgdt/main/docs/schemas/publish-profile.schema.json",
          "connection": "SHOP_STAGING",
          "variables": { "Environment": "staging" },
          "dropObjectsNotInSource": true,
          "transactionMode": "perBatch",
          "lockTimeout": 5,
          "excludeSchemas": ["audit", "tmp"],
        }
        """;

    [Fact]
    public async Task A_profile_has_options_variables_and_the_name_of_the_connection()
    {
        var (profile, diagnostics) = Read($"\uFEFF{Everything}");

        diagnostics.Should().BeEmpty();
        profile!.ConnectionVariable.Should().Be("SHOP_STAGING");
        profile.Variables.Should().ContainSingle().Which.Should().Be(KeyValuePair.Create("Environment", "staging"));
        profile.Options.Get(DeploymentOptions.DropObjectsNotInSource).Should().BeTrue();
        profile.Options.Get(DeploymentOptions.TransactionMode).Should().Be(TransactionMode.PerBatch);
        profile.Options.Get(DeploymentOptions.LockTimeout).Should().Be(5);
        profile.Options.Get(ComparisonOptions.ExcludeSchemas).Should().Equal("audit", "tmp");
        profile.Options.Get(DeploymentOptions.BlockOnPossibleDataLoss).Should().BeTrue();

        (await SchemaAsync()).Validate(JsonNode.Parse(Everything, documentOptions: new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true })!.ToJsonString()).Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{ "connection": "Host=db;Password=hunter2" }""", "connection is the name of an environment variable")]
    [InlineData("""{ "variables": { "Token": 1 } }""", "Token")]
    [InlineData("""{ "variables": [] }""", "variables")]
    [InlineData("""{ "dropEverything": true }""", "dropEverything")]
    [InlineData("""{ "DropObjectsNotInSource": true }""", "DropObjectsNotInSource")]
    [InlineData("""{ "transactionMode": "both" }""", "transactionMode")]
    [InlineData("""{ "lockTimeout": -1 }""", "lockTimeout")]
    [InlineData("""{ "excludeSchemas": "a" }""", "excludeSchemas")]
    [InlineData("""{ "dropObjectsNotInSource": "true" }""", "dropObjectsNotInSource")]
    [InlineData("[]", "object")]
    public async Task A_wrong_profile_is_an_error(string json, string reason)
    {
        var (profile, diagnostics) = Read(json);

        profile.Should().BeNull();
        ProductAssemblies.Render(diagnostics).Should().StartWith("pgdt: error PGDT0017: ").And.Contain("p.json").And.Contain(reason).And.NotContain("hunter2");
        (await SchemaAsync()).Validate(json).Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("{\n \"connection\": ", "Line 2")]
    [InlineData("""{ "lockTimeout": 1, "lockTimeout": 2 }""", "twice")]
    public void A_profile_that_is_not_json_is_an_error(string json, string reason) =>
        ProductAssemblies.Render(Read(json).Diagnostics).Should().StartWith("pgdt: error PGDT0017: ").And.Contain(reason);

    [Fact]
    public void The_schema_and_the_documentation_have_exactly_the_options()
    {
        var properties = JsonNode.Parse(File.ReadAllText(DeploymentScriptTests.SchemaPath("publish-profile")))!["properties"]!.AsObject();
        var page = File.ReadAllText(Path.Combine(Path.GetDirectoryName(DeploymentScriptTests.SchemaPath("x"))!, "..", "user", "reference", "publish-profile.md"));

        properties.Select(property => property.Key).Should().BeEquivalentTo(["$schema", "connection", "variables", .. Options.Options.Values.Select(option => option.Name)]);
        foreach (var option in Options.Options.Values)
        {
            page.Should().Contain($"| `{option.Name}` |");
            if (option.Choices is { IsDefaultOrEmpty: false } choices)
            {
                properties[option.Name]!["enum"]!.AsArray().Select(value => value!.GetValue<string>()).Should().Equal(choices, option.Name);
            }
        }
    }

    private static async Task<JsonSchema> SchemaAsync() =>
        await JsonSchema.FromFileAsync(DeploymentScriptTests.SchemaPath("publish-profile"), TestContext.Current.CancellationToken);

    private static (PublishProfile? Profile, IReadOnlyList<Diagnostic> Diagnostics) Read(string json)
    {
        var diagnostics = new DiagnosticBag();
        var profile = PublishProfile.Read(Encoding.UTF8.GetBytes(json), "p.json", Options, diagnostics);
        return (profile, diagnostics.ToImmutable());
    }
}
