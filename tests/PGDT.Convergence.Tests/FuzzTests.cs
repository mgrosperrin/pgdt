using System.Text;
using PGDT.Comparison;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Core.Refactoring;
using PGDT.Deployment;
using PGDT.Elements;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

/// <summary>What nobody would write is an error in the project of a user, never one of PGDT.</summary>
[UnitTest]
public sealed class FuzzTests
{
    private static readonly string[] Words =
    [
        "", " ", ";", "(", ")", ",", ".", "'", "\"", "$$", "$a$", "--", "/*", "*/", "\0", "\r\n", "é😀", "::", "[]", "=", "*", "0", "-1", "99999999999999999999", "1e999", "NULL", "NOT ", "DEFAULT ",
        "SELECT ", "FROM ", "WHERE ", "AS ", "ON ", "IN ", "WITH RECURSIVE a AS (SELECT * FROM a) ", "REFERENCES t", "PRIMARY KEY", "UNIQUE", "CHECK (true)", "INHERITS (t)", "PARTITION BY RANGE (id)", "LIKE t",
        "CREATE ", "TABLE ", "VIEW ", "FUNCTION ", "TYPE ", "INDEX ", "ALTER TABLE t ", "DROP ", "OWNER TO x", "GRANT ALL ON ", "COMMENT ON ", "public.", "\"\"", "U&\"\\0041\"", "E'\\x00'", "id", "t", "int", "text", "pg_catalog.",
        "varchar(0)", "numeric(-1, 5000)", "SETOF ", "BEGIN ", "END; ", "LOOP ", "DECLARE x t%ROWTYPE; ", "EXECUTE '", "RETURN ", "COLLATE \"C\"", "GENERATED ALWAYS AS (id) STORED", "ROW(", "ARRAY[", "CASE ", "OVER (", "LATERAL ",
    ];

    private static readonly string[] Json = ["", "{", "}", "[", "]", ",", ":", "null", "true", "-1", "1e999", "\"\"", "\"a\"", "\\u0000", "\\ud800", "{}", "[]", "[null]", "é", "//", "\"name\": \"x\", "];

    private static readonly OptionRegistry Options = new(ProductAssemblies.All);

    [Fact]
    public void A_damaged_script_never_breaks_anything()
    {
        var (token, valid) = (TestContext.Current.CancellationToken, 0);
        var cases = ConvergenceCase.All().Select(row => row.Data.Item1).Distinct().Select(ConvergenceCase.Read)
            .Concat(ConvergenceCase.AllMutations().Select(row => row.Data.Item1).Distinct().Select(name => ConvergenceCase.ReadMutation(name).Before)).ToList();
        Fuzz.Run(2000, random =>
        {
            var project = cases[random.Next(cases.Count)];
            var before = ConvergenceHarness.Create(project, 18);
            var (path, text) = project.Files[random.Next(project.Files.Count)];
            var script = SourceText.From(Fuzz.Damage(random, text.Text, Words));

            var after = before.WithChangedFile(path, script).GetResult(token);

            // Someone reads each message, with a place that is in the file.
            ProductAssemblies.Render(after.Diagnostics).Should().NotBeNull();
            foreach (var place in after.Diagnostics.Select(diagnostic => diagnostic.Location).OfType<SourceLocation>().Where(place => place.Path == path))
            {
                place.Span.End.Should().BeLessThanOrEqualTo(script.Length);
            }

            ModelJson.Deserialize(ModelJson.Serialize(after.Model)).Should().Be(after.Model);

            // Nothing compares nor deploys a project with errors.
            if (!after.HasErrors && before.GetResult(token) is { HasErrors: false } start)
            {
                Interlocked.Increment(ref valid);
                foreach (var (source, target) in new[] { (after.Model, start.Model), (start.Model, after.Model) })
                {
                    DeploymentPlanner.Plan(ElementKinds.All, ModelComparer.Compare(ElementKinds.All, source, target, OptionSet.Default), 18).Should().NotBeNull();
                }
            }
        });
        valid.Should().BePositive();
        TestContext.Current.TestOutputHelper?.WriteLine($"{valid} projects were still valid");
    }

    [Fact]
    public void A_damaged_file_of_the_user_is_explained()
    {
        const string log = """
            { "formatVersion": 1, "operations": [
              { "id": "0b0a3a9c-4a3d-4a3b-9a52-8f6a1c1c7c11", "time": "2026-12-01T10:00:00Z", "operation": "rename", "kind": "table", "from": "public.a", "to": "public.b" },
              { "id": "0b0a3a9c-4a3d-4a3b-9a52-8f6a1c1c7c12", "time": "2026-12-01T10:00:01Z", "operation": "move-schema", "kind": "table", "from": "public.b", "to": "app.b" } ] }
            """;
        const string profile = """{ "connection": "SHOP", "blockOnPossibleDataLoss": true, "lockTimeout": 5, "includeSchemas": ["app"], "variables": { "Name": "x" } }""";
        Fuzz.Run(4000, random =>
        {
            var diagnostics = new DiagnosticBag();
            if (Refactorlog.Read(Encoding.UTF8.GetBytes(Fuzz.Damage(random, log, Json)), "p.refactorlog.json", diagnostics) is null)
            {
                diagnostics.ToImmutable().Should().NotBeEmpty();
            }

            diagnostics = new();
            if (PublishProfile.Read(Encoding.UTF8.GetBytes(Fuzz.Damage(random, profile, Json)), "p.publish.json", Options, diagnostics) is null)
            {
                diagnostics.ToImmutable().Should().NotBeEmpty();
            }

            ProductAssemblies.Render(diagnostics.ToImmutable()).Should().NotBeNull();
        });
    }

    [Theory]
    [InlineData("SELECT ", "(", "1", ")")]
    [InlineData("SELECT ", "NOT ", "true", "")]
    [InlineData("SELECT 1", " + 1", "", "")]
    [InlineData("SELECT * FROM ", "(SELECT * FROM ", "t", ") x")]
    [InlineData("SELECT ", "CASE WHEN true THEN ", "1", " END")]
    [InlineData("SELECT 1", " UNION ALL SELECT 1", "", "")]
    public void A_query_can_be_as_deep_as_it_wants(string start, string open, string middle, string close)
    {
        foreach (var depth in new[] { 100, 3_000, 50_000 })
        {
            var query = new StringBuilder(start).Insert(start.Length, open, depth).Append(middle).Insert(start.Length + (open.Length * depth) + middle.Length, close, depth);
            var project = ProjectCompilation.Create(ElementKinds.All, new()).WithAddedFile("a.sql", SourceText.From($"CREATE TABLE t (id int); CREATE VIEW v AS {query}; CREATE TABLE after (id int);"));

            var result = project.GetResult(TestContext.Current.CancellationToken);

            // PostgreSQL has a limit too.
            (result.HasErrors || result.Model.Find(ElementId.Parse("view:public.v")) is not null).Should().BeTrue();
            result.Model.Find(ElementId.Parse("table:public.after")).Should().NotBeNull();
            (depth > 100 || !result.HasErrors).Should().BeTrue("people write such queries");
        }
    }
}
