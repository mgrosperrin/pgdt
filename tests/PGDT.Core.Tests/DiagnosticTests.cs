using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.TestKit.ToyKinds;
using PGDT.Text;

namespace PGDT.Core.Tests;

[UnitTest]
public class DiagnosticTests
{
    private static readonly DiagnosticFormatter Formatter = new(ProductAssemblies.Messages, CultureInfo.InvariantCulture);

    [Fact]
    public void Formats()
    {
        var located = At(4, "tables\\é.sql");

        Formatter.ToMSBuild(located).Should().StartWith("tables/é.sql(2,2): error PGDT2001: The name aaa");
        Formatter.ToText(located).Should().StartWith("error PGDT2001: The name aaa").And.EndWith("\n  tables/é.sql(2,2)\n");
        Formatter.ToMSBuild(NameDiagnostics.CheckLength(new string('a', 64), null)!).Should().StartWith("pgdt: error PGDT2001: ");
        Formatter.ToMSBuild(new(Toy.EmptyTable, null, new Message("PGDT9001", new MessageArgument("table", "a\nb"))))
            .Should().Be("pgdt: warning PGDT9001: The table a b has no column.");
    }

    [Fact]
    public void Json_has_the_id_and_the_arguments()
    {
        var diagnostics = new[] { At(4, "a.sql"), new Diagnostic(Toy.EmptyTable, null, new Message("PGDT9001",
            new MessageArgument("table", new Message("toy.table.displayName")))) };

        AmbientCulture.ForEach(() => ToJson(Formatter)).Distinct().Should().ContainSingle();
        Snapshot.Json(ToJson(Formatter));

        string ToJson(DiagnosticFormatter formatter)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new() { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schemaVersion", 1);
                formatter.WriteJson(writer, diagnostics);
                writer.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
        }
    }

    [Fact]
    public void A_bag_sorts_and_removes_duplicates()
    {
        var bag = new DiagnosticBag();
        bag.AddRange([At(4, "b.sql"), At(4, "a.sql"), At(0, "b.sql"), At(4, "a.sql")]);

        bag.ToImmutable().Select(diagnostic => diagnostic.Location!.ToString()).Should().Equal("a.sql(2,2)", "b.sql(1,1)", "b.sql(2,2)");
    }

    [Fact]
    public void The_project_changes_severities()
    {
        var warning = new Diagnostic(Toy.EmptyTable, null, new Message("PGDT9001"));
        var error = At(0, "a.sql");

        Severity(new(), warning).Should().Be(DiagnosticSeverity.Warning);
        Severity(new() { TreatWarningsAsErrors = true }, warning).Should().Be(DiagnosticSeverity.Error);
        Severity(new() { WarningsAsErrors = ["PGDT9001"] }, warning).Should().Be(DiagnosticSeverity.Error);
        Severity(new() { WarningsAsErrors = ["PGDT9002"] }, warning).Should().Be(DiagnosticSeverity.Warning);
        Severity(new() { NoWarn = ["PGDT9001"], TreatWarningsAsErrors = true }, warning).Should().BeNull();
        Severity(new() { NoWarn = ["PGDT2001"] }, error).Should().Be(DiagnosticSeverity.Error);

        static DiagnosticSeverity? Severity(DiagnosticOptions options, Diagnostic diagnostic) => options.Apply(diagnostic)?.Severity;
    }

    [Theory]
    [InlineData("PGDT201")]
    [InlineData("PGDT6001")]
    [InlineData("ABCD2001")]
    [InlineData("PGDT200x")]
    public void Codes_have_one_form(string code)
    {
        var create = () => new DiagnosticDescriptor(code, DiagnosticSeverity.Error);

        create.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_diagnostic_has_the_message_of_its_code()
    {
        var create = () => new Diagnostic(Toy.EmptyTable, null, new Message("PGDT9002"));

        create.Should().Throw<ArgumentException>();
    }

    private static Diagnostic At(int offset, string path) =>
        NameDiagnostics.CheckLength(new string('a', 64), SourceLocation.Create(path, SourceText.From("é\n\nabc".Remove(1, 1)), new(offset > 0 ? 3 : 0, 1)))!;
}
