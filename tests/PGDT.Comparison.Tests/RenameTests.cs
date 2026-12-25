using System.Runtime.CompilerServices;
using System.Text;
using NJsonSchema;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Core.Refactoring;
using PGDT.Elements;
using PGDT.Text;

namespace PGDT.Comparison.Tests;

/// <summary>Which operations of a Refactorlog count, for a database in any state.</summary>
[UnitTest]
public class RenameTests
{
    private const string AToB = "table:public.a > table:public.b";
    private const string BToC = "table:public.b > table:public.c";

    [Theory]

    // The rule of ADR 0003: the Source has the new name only, and the Target the old one only.
    [InlineData("b", "a", "a > b", AToB)]
    [InlineData("b", "b", "", AToB)]
    [InlineData("b", "", "", AToB)]
    [InlineData("a", "a", "", AToB)]
    [InlineData("", "a", "", AToB)]
    [InlineData("b", "a b", "PGDT5003", AToB)]
    [InlineData("a b", "a", "PGDT5003", AToB)]
    [InlineData("a b", "a b", "", AToB)]

    // A chain, from any place in it.
    [InlineData("c", "a", "a > c", AToB, BToC)]
    [InlineData("c", "b", "b > c", AToB, BToC)]
    [InlineData("c", "c", "", AToB, BToC)]
    [InlineData("c", "a b", "b > c", AToB, BToC)]

    // There and back.
    [InlineData("a", "b", "b > a", AToB, "table:public.b > table:public.a")]
    [InlineData("a", "a", "", AToB, "table:public.b > table:public.a")]

    // One takes the name that another one leaves.
    [InlineData("b c", "a b", "b > c, a > b", BToC, AToB)]
    [InlineData("b c", "b c", "", BToC, AToB)]

    // Two that exchange their names: both states have both names, so nobody can know.
    [InlineData("a b", "a b", "", "table:public.a > table:public.t", "table:public.b > table:public.a", "table:public.t > table:public.b")]
    public void An_operation_counts_when_it_is_still_to_do(string source, string target, string expected, params string[] log)
    {
        var comparison = Compare(Tables(source), Tables(target), log);

        string.Join(' ', (string[])[.. Codes(comparison), string.Join(", ", RenamesOf(comparison))]).Trim().Should().Be(expected);

        static string Tables(string names) => string.Concat(names.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(name => $"CREATE TABLE {name} (id int);"));
    }

    [Fact]
    public void Names_follow_what_contains_them()
    {
        // The column was renamed when its table and its schema had their old names.
        const string Source = "CREATE SCHEMA shop; CREATE TYPE shop.state AS ENUM ('open'); CREATE TABLE shop.purchase (number int, state shop.state DEFAULT 'open', CONSTRAINT positive CHECK (number > 0));";
        const string Target = "CREATE SCHEMA app; CREATE TYPE app.state AS ENUM ('new'); CREATE TABLE app.orders (id int, state app.state DEFAULT 'new', CONSTRAINT positive CHECK (id > 0));";
        string[] log =
        [
            "column:app.orders.id > column:app.orders.number", "table:app.orders > table:app.purchase", "enum-value:app.state.new > enum-value:app.state.open", "schema:app > schema:shop",
        ];

        var comparison = Compare(Source, Target, log);

        Codes(comparison).Should().BeEmpty();
        comparison.Differences.SelectMany(Flatten).Where(difference => difference.Kind != DifferenceKind.Alter || !difference.Properties.IsEmpty)
            .Should().OnlyContain(difference => difference.RenamedFrom != null && difference.Properties.IsEmpty, "only names change");
        Compare(Source, Source, log).Differences.Should().BeEmpty();
    }

    [Theory]
    [InlineData("CREATE TABLE app.b (id int);", "CREATE TABLE a (id int);", "a > app.b", "table:public.a > table:public.b", "table:public.b > table:app.b")]
    [InlineData("CREATE TABLE app.t (id serial);", "CREATE TABLE t (id serial);", "t > app.t", "table:public.t > table:app.t")]
    public void Something_goes_to_another_schema(string source, string target, string expected, params string[] log)
    {
        var comparison = Compare("CREATE SCHEMA app;" + source, "CREATE SCHEMA app;" + target, log);

        string.Join(' ', (string[])[.. Codes(comparison), string.Join(", ", RenamesOf(comparison))]).Trim().Should().Be(expected);
    }

    [Fact]
    public void Something_of_another_kind_can_have_the_name()
    {
        var comparison = Compare("CREATE TABLE b (id int);", "CREATE TABLE a (id int); CREATE TABLE o (id int); CREATE INDEX b ON o (id);", [AToB]);

        ProductAssemblies.Render(comparison.Diagnostics).Should().Contain("error PGDT5004").And.Contain("in the target, public.o.b has this name.");
        RenamesOf(comparison).Should().BeEmpty();
    }

    [Fact]
    public void The_sequence_of_a_column_is_the_same_whatever_its_name()
    {
        // Someone renamed the table, or gave the sequence another name.
        const string Target = "CREATE SEQUENCE a_id_seq AS int OWNED BY b.id; CREATE TABLE b (id int NOT NULL DEFAULT nextval('a_id_seq'));";

        RenamesOf(Compare("CREATE TABLE b (id serial);", Target, [])).Should().Equal("a_id_seq > b_id_seq");

        // The script has another one on purpose.
        foreach (var name in new[] { "new_seq", "b_id_seq", "b_id_seq2026" })
        {
            RenamesOf(Compare($"CREATE SEQUENCE {name} AS int START WITH 1000 OWNED BY b.id; CREATE TABLE b (id int NOT NULL DEFAULT nextval('{name}'));", Target, [])).Should().BeEmpty(name);
        }
    }

    [Fact]
    public void Another_sequence_with_the_name_stops_the_deployment()
    {
        var comparison = Compare("CREATE TABLE b (id serial);", "CREATE TABLE a (id serial); CREATE SEQUENCE b_id_seq;", [AToB]);

        ProductAssemblies.Render(comparison.Diagnostics).Should().Contain("error PGDT5004").And.Contain("in the target, public.b_id_seq has this name.");
    }

    [Fact]
    public void The_first_owner_of_a_name_can_be_gone()
    {
        // Column a became z, which is no longer in the project, and another column a became c.
        string[] log = ["column:public.t.a > column:public.t.z", "column:public.t.a > column:public.t.c"];

        var comparison = Compare("CREATE TABLE t (k int, c int);", "CREATE TABLE t (a int, k int);", log);
        RenamesOf(comparison).Should().BeEmpty();
        ProductAssemblies.Render(comparison.Diagnostics).Should().Contain("warning PGDT5003").And.Contain("the first one is no longer in the project");

        // With z in the target, a is the second one.
        Compare("CREATE TABLE t (k int, c int);", "CREATE TABLE t (z int, a int, k int);", log).Differences.SelectMany(Flatten).Select(difference => difference.RenamedFrom).OfType<ElementId>()
            .Should().Equal(ElementId.Parse("column:public.t.a"));
    }

    [Fact]
    public void A_deployment_that_stopped_in_the_middle_is_seen() =>
        Codes(Compare("CREATE TABLE b (id int);", "CREATE TABLE pgdt_rename_1 (id int);", [AToB])).Should().Equal("PGDT5005");

    [Fact]
    public void What_the_options_leave_out_is_not_renamed()
    {
        var comparison = Compare("CREATE TABLE b (id int);", "CREATE TABLE a (id int);", [AToB], OptionSet.Default.With(ComparisonOptions.ExcludeObjectTypes, ["table"]));

        comparison.Differences.Should().BeEmpty();
        Codes(comparison).Should().BeEmpty();
    }

    [Fact]
    public void An_unknown_kind_is_ignored() =>
        Codes(Compare("CREATE TABLE b (id int);", "CREATE TABLE a (id int);", ["rocket:public.a > rocket:public.b", AToB])).Should().Equal("PGDT0022");

    [Fact]
    public async Task A_file_is_read_as_it_was_written()
    {
        var log = LogOf([AToB, "schema:app > schema:\"The shop\"", "table:public.x > table:app.x"]);
        var problems = new DiagnosticBag();

        var read = Refactorlog.Read(log.Write(), "a.refactorlog.json", problems)!;

        problems.ToImmutable().Should().BeEmpty();
        read.Operations.Should().Equal(log.Operations);
        var schema = await JsonSchema.FromFileAsync(SchemaPath(), TestContext.Current.CancellationToken);
        schema.Validate(Encoding.UTF8.GetString(log.Write())).Should().BeEmpty();
        Refactorlog.Merge([read, log]).Operations.Should().Equal(log.Operations, "an id counts once");
    }

    [Theory]
    [InlineData("{", "PGDT0020")]
    [InlineData("[]", "PGDT0020")]
    [InlineData("""{ "formatVersion": 2, "operations": [] }""", "PGDT0020")]
    [InlineData("""{ "formatVersion": 1, "operations": [ { "operation": "split" } ] }""", "PGDT0021")]
    [InlineData("""{ "formatVersion": 1, "operations": [ { "operation": "rename", "kind": "table", "id": "0197a2f4-0000-7000-8000-000000000000", "time": "2026-01-01T00:00:00Z", "from": "a.b", "to": "c.d" } ] }""", "PGDT0020")]
    [InlineData("""{ "formatVersion": 1, "operations": [ { "operation": "rename", "kind": "table" } ] }""", "PGDT0020")]
    public void A_wrong_file_is_reported(string text, string code)
    {
        var problems = new DiagnosticBag();

        var log = Refactorlog.Read(Encoding.UTF8.GetBytes(text), "a.refactorlog.json", problems);

        problems.ToImmutable().Should().ContainSingle().Which.Code.Should().Be(code);
        (log is null).Should().Be(code == "PGDT0020");
    }

    private static string SchemaPath([CallerFilePath] string path = "") =>
        Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "docs", "schemas", "refactorlog.schema.json");

    private static IEnumerable<string> Codes(ModelComparison comparison) => comparison.Diagnostics.Select(diagnostic => diagnostic.Code);

    // The sequence of a serial column goes with its table, without a word.
    private static IEnumerable<string> RenamesOf(ModelComparison comparison) => comparison.Differences.Select(item => item.Difference).Where(difference => difference.RenamedFrom is not null)
        .OrderByDescending(difference => difference.Id)
        .Select(difference => $"{Short(difference.RenamedFrom!)} > {Short(difference.Id)}");

    private static string Short(ElementId id) => id.ToDisplay().Replace("public.", "", StringComparison.Ordinal);

    private static IEnumerable<Difference> Flatten(ReportedDifference difference) => Flatten(difference.Difference);

    private static IEnumerable<Difference> Flatten(Difference difference) => difference.Children.SelectMany(Flatten).Prepend(difference);

    private static ModelComparison Compare(string source, string target, string[] log, OptionSet? options = null) =>
        ModelComparer.Compare(ElementKinds.All, Compile(source), Compile(target), options, LogOf(log), isTargetDatabase: true);

    private static Refactorlog LogOf(string[] log) => Renames.Log(log.Select(line => line.Split(" > ")).Select(parts => (parts[0], parts[1])));

    private static Model Compile(string text)
    {
        var result = ProjectCompilation.Create(ElementKinds.All, new ProjectOptions()).WithAddedFile("a.sql", SourceText.From(text)).GetResult(TestContext.Current.CancellationToken);
        ProductAssemblies.Render(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)).Should().BeEmpty();
        return result.Model;
    }
}
