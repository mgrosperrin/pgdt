using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using NJsonSchema;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Options;
using PGDT.Package;
using PGDT.TestKit.ToyKinds;

namespace PGDT.Deployment.Tests;

[UnitTest]
public sealed class DeploymentScriptTests
{
    private const string Source = """
        CREATE TABLE app.orders (id int, customer bigint, note text, CONSTRAINT fk FOREIGN KEY (customer) REFERENCES app.customers);
        CREATE TABLE app.customers (id int) PARTITION BY RANGE (id);
        CREATE VIEW app.names AS SELECT id FROM app.customers;
        CREATE FUNCTION app.f() RETURNS text LANGUAGE sql AS $$SELECT 'it''s'$$;
        """;

    private const string Target = """
        CREATE TABLE app.orders (id int, customer int, CONSTRAINT fk FOREIGN KEY (customer) REFERENCES app.customers);
        CREATE TABLE app.customers (id int);
        CREATE VIEW app.names AS SELECT id FROM app.customers;
        CREATE TABLE app.old (id int);
        """;

    [Fact]
    public void A_script_has_everything_to_read_and_to_run()
    {
        Snapshot.Sql(Script().ToString(), "single");
        Snapshot.Sql(Script(options => options.With(DeploymentOptions.TransactionMode, TransactionMode.PerBatch).With(DeploymentOptions.LockTimeout, 5).With(DeploymentOptions.StatementTimeout, 1200)
            .With(DeploymentOptions.BlockOnPossibleDataLoss, false)).ToString(), "per-batch");
        Snapshot.Sql(Script(options => options.With(DeploymentOptions.TransactionMode, TransactionMode.None).With(DeploymentOptions.BlockOnPossibleDataLoss, false)).ToString(), "none");
    }

    [Fact]
    public void The_machine_does_not_change_the_script() =>
        AmbientCulture.ForEach(() => Script().ToString()).Distinct().Should().ContainSingle();

    [Fact]
    public void What_cannot_be_in_a_transaction_is_between_two()
    {
        var script = Script(change: operation => operation with { NonTransactional = operation.Element.Name.Name == "names" && operation.Kind == OperationKind.Create });

        script.Steps.SelectMany(step => step.Statements.Select(statement => statement.IsTransactionControl ? statement.Sql : step.Operation is { NonTransactional: true } ? "outside" : "inside"))
            .Where((text, index) => index == 0 || text != "inside").Should().Equal("inside", "BEGIN", "COMMIT", "outside", "BEGIN", "COMMIT");
        script.ToString().Should().Contain("-- Some steps cannot run in a transaction.");
    }

    [Fact]
    public void There_is_nothing_to_run_without_a_change()
    {
        var script = Create(Plan("", "", OptionSet.Default), Content([], []), out _)!;

        script.Steps.Should().BeEmpty();
        script.Count.Should().Be(0);
        script.ToString().Should().EndWith("-- Steps: 0\n");
    }

    [Theory]
    [InlineData("-- Nothing yet.")]
    [InlineData("SELECT 1 -- a; b")]
    [InlineData("SELECT 1 /* ; */ ; -- c")]
    [InlineData("SELECT 1;\nSELECT 2")]
    [InlineData("")]
    public void The_text_and_the_statements_are_the_same(string userScript)
    {
        var script = Script(after: userScript);

        var text = Text.SourceText.From(script.ToString());
        Parsing.PostgresSqlParser.Instance.Split(text).Select(text.GetText).Should().Equal(script.Steps.SelectMany(step => step.Statements).Select(statement => statement.Sql));
    }

    [Theory]
    [InlineData("SELECT '${Name}', $${Name}$$, $$${Name}$$, ${Other_1}, $Name, ${1}", "SELECT 'x y', $${Name}$$, $$x y$$, 2, $Name, ${1}")]
    [InlineData("${Name}${Name}", "x yx y")]
    public void Variables_are_replaced(string text, string expected)
    {
        var undefined = new HashSet<string>();
        ScriptVariables.Replace(text, new Dictionary<string, string> { ["Name"] = "x y", ["Other_1"] = "2" }, new HashSet<string>(), undefined).Should().Be(expected);
        undefined.Should().BeEmpty();
    }

    [Fact]
    public void A_variable_without_a_value_is_an_error()
    {
        Create(Plan("", "", OptionSet.Default), Content(["SELECT ${B}, ${A}, ${B}, ${Secret}"], []), out var diagnostics).Should().BeNull();

        diagnostics.Select(diagnostic => diagnostic.Message.ToString()).Should().HaveCount(2).And.NotContain(message => message.Contains("hunter2", StringComparison.Ordinal));
        ProductAssemblies.Render(diagnostics).Should().StartWith("pgdt: error PGDT4008: The variable A has no value.");
    }

    [Theory]
    [InlineData("COMMIT", true)]
    [InlineData("-- x\n BEGIN; SELECT 1", true)]
    [InlineData("SELECT 1; /* x */ rollback work", true)]
    [InlineData("END", true)]
    [InlineData("START TRANSACTION", true)]
    [InlineData("PREPARE TRANSACTION 'x'", true)]
    [InlineData("PREPARE x AS SELECT 1", false)]
    [InlineData("SAVEPOINT a; ROLLBACK TO a; ROLLBACK TRANSACTION TO SAVEPOINT a", false)]
    [InlineData("DO $$ BEGIN NULL; END $$; SELECT 'COMMIT'", false)]
    public void A_script_cannot_end_the_transaction(string script, bool isRefused)
    {
        Create(Plan("", "", OptionSet.Default), Content([script], []), out var diagnostics);
        diagnostics.Select(diagnostic => diagnostic.Code).Should().Equal(isRefused ? ["PGDT4012"] : []);

        // It can when there is none, unless everything has to be cancelled at the end.
        var none = Plan("", "", OptionSet.Default.With(DeploymentOptions.TransactionMode, TransactionMode.None));
        Create(none, Content([script], []), out diagnostics).Should().NotBeNull();
        Create(none, Content([script], []) with { IsTrial = true }, out diagnostics);
        diagnostics.Should().HaveCount(isRefused ? 1 : 0);
    }

    [Fact]
    public void A_script_must_be_text()
    {
        var content = Content([], []) with { PreDeploymentScripts = [new("latin.sql", new byte[] { 0x53, 0xE9 })] };

        Create(Plan("", "", OptionSet.Default), content, out var diagnostics).Should().BeNull();

        ProductAssemblies.Render(diagnostics).Should().Be("pgdt: error PGDT4013: The script latin.sql is not in UTF-8.\n");
    }

    [Fact]
    public async Task A_report_is_text_markdown_or_json()
    {
        var plan = Plan(Source, Target, OptionSet.Default);
        plan = plan with { Operations = [plan.Operations[0] with { NonTransactional = true }, .. plan.Operations[1..]] };
        var content = Content(["SELECT 1"], ["SELECT 2"]);
        var deployment = new PreparedDeployment(plan, [new(DeploymentMessages.PreflightRoles(), []), new(DeploymentMessages.PreflightDataLoss(), plan.Diagnostics)], null,
            [.. plan.Diagnostics, new Diagnostic(RolesCheck.MissingRole, null, DeploymentMessages.PGDT4009("bob"))]);

        Snapshot.Text(Report(CultureInfo.InvariantCulture).ToText(), "text");
        Snapshot.Text(Report(CultureInfo.InvariantCulture).ToMarkdown(), "markdown");
        Snapshot.Text(Report(PseudoLocale.Culture).ToText(), "pseudo");
        var json = ReportRenderer.ToJson(writer =>
        {
            writer.WriteNumber("schemaVersion", 1);
            Report(CultureInfo.InvariantCulture).WriteJson(writer);
            new DiagnosticFormatter(ProductAssemblies.Messages, CultureInfo.InvariantCulture).WriteJson(writer, deployment.Diagnostics);
        });
        Snapshot.Json(json);
        var schema = await JsonSchema.FromFileAsync(SchemaPath("report-result"), TestContext.Current.CancellationToken);
        schema.Validate(json).Should().BeEmpty();
        schema.Validate(json.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2", StringComparison.Ordinal)).Should().NotBeEmpty();

        DeploymentReport Report(CultureInfo culture) => new(ProductAssemblies.Messages, culture, content, deployment);
    }

    [Theory]
    [InlineData("report-result")]
    [InlineData("compare-result")]
    public void The_schemas_have_every_kind_of_risk(string schema) =>
        System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SchemaPath(schema)))!.ToJsonString().Should().Contain(
            $"\"enum\":[{string.Join(',', Enum.GetNames<RiskKind>().Select(name => $"\"{char.ToLowerInvariant(name[0])}{name[1..]}\""))}]");

    internal static string SchemaPath(string name, [System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "docs", "schemas", $"{name}.schema.json");

    private static DeploymentScript Script(Func<OptionSet, OptionSet>? options = null, Func<Operation, Operation>? change = null, string after = "-- Nothing yet.")
    {
        var plan = Plan(Source, Target, options is null ? OptionSet.Default : options(OptionSet.Default));
        plan = plan with { Operations = [.. plan.Operations.Select((operation, index) => (change ?? (item => item))(index == 0 ? operation with { Roles = ["app owner", "bob's"] } : operation))] };
        var script = Create(plan, Content(["-- Before.\nSELECT '${Name}';\n\nSELECT ${Secret} -- no semicolon"], [after]), out var diagnostics);
        diagnostics.Should().BeEmpty();
        return script!;
    }

    private static DeploymentScript? Create(DeploymentPlan plan, ScriptContent content, out ImmutableArray<Diagnostic> diagnostics)
    {
        var bag = new DiagnosticBag();
        var script = DeploymentScript.Create(plan, content, ProductAssemblies.Messages, bag);
        diagnostics = bag.ToImmutable();
        return script;
    }

    private static ScriptContent Content(string[] before, string[] after) => new("1.2.3", new("Shop", 18, "1.0.0"), new("db:5432/shop\nDROP TABLE x;", 17, ServerVersion: "17.2"))
    {
        PreDeploymentScripts = [.. before.Select(text => new PackageFile("scripts/before.sql", Encoding.UTF8.GetBytes(text)))],
        PostDeploymentScripts = [.. after.Select(text => new PackageFile("scripts/after.sql", Encoding.UTF8.GetBytes(text)))],
        Variables = ImmutableSortedDictionary<string, string>.Empty.Add("Name", "x y").Add("Secret", "'hunter2'"),
    };

    private static DeploymentPlan Plan(string source, string target, OptionSet options) =>
        DeploymentPlanner.Plan(ToyProject.Kinds, ModelComparer.Compare(ToyProject.Kinds, ToyProject.Compile(source), ToyProject.Compile(target), options), 17);
}
