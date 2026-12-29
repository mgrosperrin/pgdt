using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using NJsonSchema;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Package;
using PGDT.TestKit.ToyKinds;
using PGDT.Text;

namespace PGDT.Comparison.Tests;

[UnitTest]
public sealed class ComparisonReportTests
{
    [Fact]
    public void People_read_text() => Snapshot.Text(Everything().ToText());

    [Fact]
    public void People_read_markdown() => Snapshot.Text(Everything().ToMarkdown());

    [Fact]
    public void Texts_follow_the_language()
    {
        Snapshot.Text(Everything(PseudoLocale.Culture).ToText(), "text");
        Snapshot.Text(Everything(PseudoLocale.Culture).ToMarkdown(), "markdown");
    }

    [Fact]
    public async Task Programs_read_json()
    {
        var json = ToJson(Everything());

        Snapshot.Json(json);
        var schema = await JsonSchema.FromFileAsync(
            Path.Combine(RepositoryRoot(), "docs", "schemas", "compare-result.schema.json"), TestContext.Current.CancellationToken);
        schema.Validate(json).Should().BeEmpty();
        schema.Validate(json.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2", StringComparison.Ordinal)).Should().NotBeEmpty();

        // Only the texts change.
        Strip(ToJson(Everything(PseudoLocale.Culture))).Should().Be(Strip(json));

        static string Strip(string json) => string.Join('\n', json.Split('\n').Where(line => !line.Contains("\"message\":", StringComparison.Ordinal)));
    }

    [Fact]
    public void No_difference_is_said()
    {
        var report = Report(ModelComparer.Compare(ToyProject.Kinds, Model.Empty, Model.Empty));

        report.ToText().Should().EndWith("\n\nThere is no difference.\n");
        report.ToMarkdown().Should().EndWith("\n\nThere is no difference.\n");
        JsonElement.Parse(ToJson(report)).GetProperty("differences").GetArrayLength().Should().Be(0);
    }

    /// <summary>As the command line does.</summary>
    private static string ToJson(ComparisonReport report) => ReportRenderer.ToJson(writer =>
    {
        writer.WriteNumber("schemaVersion", 1);
        report.WriteJson(writer);
        new DiagnosticFormatter(ProductAssemblies.Messages, CultureInfo.InvariantCulture).WriteJson(writer, []);
    });

    private static ComparisonReport Everything(CultureInfo? culture = null)
    {
        var shell = ToyProject.Compile("CREATE TABLE shell.a (id int); CREATE TABLE shell.b (id int); COMMENT ON TABLE shell.b IS 'b'; CREATE TABLE shell.c (id int)");
        var source = ProjectCompilation.Create(ToyProject.Kinds, new(), packages: [new("Shell", PackageReferenceMode.External, shell)])
            .WithAddedFile("1.sql", SourceText.From("""
                CREATE UNLOGGED TABLE app.changed (id bigint NOT NULL, more int, code text DEFAULT 'new');
                COMMENT ON TABLE app.changed IS 'with a *star*
                and | two lines';
                CREATE TABLE app.new (id int);
                CREATE TABLE app.renamed (id int);
                """)).GetResult(TestContext.Current.CancellationToken).Model;
        var target = ToyProject.Compile("""
            CREATE TABLE app.changed (id int, less int DEFAULT 1, code text DEFAULT 'new'::text);
            CREATE TABLE app.previous (id int);
            CREATE TABLE app."Old table" (id int);
            CREATE TABLE shell.a (id int);
            CREATE TABLE shell.b (id int)
            """);
        return Report(
            ModelComparer.Compare(ToyProject.Kinds, source, target, refactorlog: Renames.Log((Toy.Table("app", "previous"), Toy.Table("app", "renamed")))), culture);
    }

    private static ComparisonReport Report(ModelComparison comparison, CultureInfo? culture = null) => new(
        ProductAssemblies.Messages, culture ?? CultureInfo.InvariantCulture, new("Shop", 18, Version: "1.2.0"), new("localhost:5432/shop", 18, ServerVersion: "18.1"), comparison);

    private static string RepositoryRoot([CallerFilePath] string path = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));
}
