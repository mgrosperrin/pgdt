using System.Globalization;
using System.Runtime.CompilerServices;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Database;
using PGDT.Elements;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

/// <summary>
/// How well PGDT knows a query again once PostgreSQL has written it in its own way (ADR 0001). Add a query to
/// <c>Views/queries.sql</c> as soon as someone finds one that it does not know again.
/// </summary>
[IntegrationTest]
public class ViewCorpusTests(PostgresFixture postgres, ConvergenceReport report)
{
    // What the step 13 of the plan asks for. It is better in fact: see the report.
    private const double MinimumProved = 0.95;

    [Theory, PostgresVersionData]
    public async Task Queries_are_known_again(int version)
    {
        var token = TestContext.Current.CancellationToken;
        report.Start("view corpus", version);
        var queries = Read(version).ToList();
        queries.Should().HaveCountGreaterThan(150);
        var project = new ConvergenceCase("view corpus",
        [
            KeyValuePair.Create("tables.sql", SourceText.From(File.ReadAllText(PathOf("tables.sql")))),
            .. queries.Select(query => KeyValuePair.Create($"{query.Name}.sql", SourceText.From($"CREATE VIEW hr.{query.Name} AS {query.Sql}"))),
        ]);
        var compiled = ConvergenceHarness.Compile(project, version);
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        foreach (var statement in ConvergenceHarness.Statements(project, compiled))
        {
            await database.ExecuteAsync(statement, token);
        }

        var problems = new DiagnosticBag();
        await using var connection = DatabaseConnection.Create(database.ConnectionString, null, _ => null, problems);
        var target = (await DatabaseReader.ReadAsync(connection!, ElementKinds.All, DatabaseReadOptions.All, problems, token))!.Model;
        var context = ModelComparer.Compare(ElementKinds.All, compiled.Model, target).Context;
        var differences = new List<string>();
        var unverifiable = new List<string>();
        var wrongTypes = new List<string>();
        foreach (var (name, sql) in queries)
        {
            var id = new ElementId("view", new("hr", name));
            var (wanted, current) = (compiled.Model.Find(id)!, target.Find(id)!);
            var kind = ElementKinds.All.Get("view");
            var query = kind.Properties.First(property => property.Name == "query");
            var result = ((IPropertyComparer)kind).Compare(query, wanted, current, context);
            if (result != ComparisonResult.Equal)
            {
                (result == ComparisonResult.Different ? differences : unverifiable).Add($"{sql}\n    -> {current.ValueOf(query)}");
            }

            var (found, expected) = (ColumnsOf(wanted), ColumnsOf(current));
            if (!found.Select(column => column.Name).SequenceEqual(expected.Select(column => column.Name)) || found.Zip(expected).Any(pair => pair.First.Type is not null && pair.First.Type != pair.Second.Type))
            {
                wrongTypes.Add($"{sql}\n    {string.Join(", ", found)}\n    {string.Join(", ", expected)}");
            }
        }

        report.Add("view corpus", version, new([.. differences], unverifiable.Count, [], []));
        TestContext.Current.TestOutputHelper!.WriteLine($"{queries.Count} queries, {unverifiable.Count} unverifiable:\n{string.Join('\n', unverifiable)}");
        wrongTypes.Should().BeEmpty("{0}", string.Join("\n", wrongTypes));
        differences.Should().BeEmpty("{0}", string.Join("\n", differences));
        unverifiable.Count.Should().BeLessThanOrEqualTo((int)(queries.Count * (1 - MinimumProved)), "{0}", string.Join("\n", unverifiable));

        static List<(string Name, string? Type)> ColumnsOf(Element view) =>
            [.. view.Children.OrderBy(child => child.Get(ColumnKind.Position)).Select(child => (child.Id.Name.Name, child.Get(ColumnKind.Type)))];
    }

    private static IEnumerable<(string Name, string Sql)> Read(int version)
    {
        var script = PostgresSqlParser.Instance.ParseScript(SourceText.From(File.ReadAllText(PathOf("queries.sql"))));
        script.Errors.Should().BeEmpty();
        var number = 0;
        var lines = File.ReadAllLines(PathOf("queries.sql"));
        foreach (var statement in script.Statements)
        {
            number++;
            var line = script.Source.GetLinePosition(statement.Span.Start).Line;
            if (line > 0 && lines[line - 1] is ['-', '-', ' ', var first, var second, '+', ..] && int.Parse($"{first}{second}", CultureInfo.InvariantCulture) > version)
            {
                continue;
            }

            yield return (string.Create(CultureInfo.InvariantCulture, $"v{number:D3}"), statement.Text);
        }
    }

    private static string PathOf(string file, [CallerFilePath] string path = "") => Path.Combine(Path.GetDirectoryName(path)!, "Views", file);
}
