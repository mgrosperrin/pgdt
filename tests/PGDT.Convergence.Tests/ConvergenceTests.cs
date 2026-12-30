using PGDT.Comparison;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

public class ConvergenceTests(PostgresFixture postgres, ConvergenceReport report)
{
    [Theory, IntegrationTest]
    [MemberData(nameof(ConvergenceCase.All), MemberType = typeof(ConvergenceCase))]
    public async Task A_database_made_from_a_project_is_not_different(string name, int version)
    {
        report.Start(name, version);
        var convergenceCase = ConvergenceCase.Read(name);
        var project = ConvergenceHarness.Compile(convergenceCase, version);
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        foreach (var statement in ConvergenceHarness.Statements(convergenceCase, project))
        {
            // Two functions can call each other. The deployment of the same project lets PostgreSQL check what they say.
            await database.ExecuteAsync($"SET check_function_bodies = off; {statement}", TestContext.Current.CancellationToken);
        }

        var result = await ConvergenceHarness.CompareAsync(project.Model, database);

        report.Add(name, version, result);
        result.Differences.Should().BeEmpty("{0}", string.Join("\n", result.Differences));
        result.Unmanaged.Should().Equal(convergenceCase.UnmanagedIn(version), "unmanaged.txt says what the scripts leave to the database");
        ProductAssemblies.Render(result.Diagnostics).Should().BeEmpty();
    }

    [Theory, IntegrationTest]
    [MemberData(nameof(ConvergenceCase.All), MemberType = typeof(ConvergenceCase))]
    public async Task A_project_can_be_published(string name, int version)
    {
        var project = ConvergenceHarness.Compile(ConvergenceCase.Read(name), version);
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);

        await ConvergenceHarness.PublishAsync(project.Model, database);

        (await ConvergenceHarness.CompareAsync(project.Model, database)).Differences.Should().BeEmpty();
        (await ConvergenceHarness.PublishAsync(project.Model, database)).Should().EndWith("-- Steps: 0\n");
    }

    [Theory, IntegrationTest]
    [MemberData(nameof(ConvergenceCase.All), MemberType = typeof(ConvergenceCase))]
    public async Task What_comes_from_a_database_can_be_published(string name, int version)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await ConvergenceHarness.PublishAsync(ConvergenceHarness.Compile(ConvergenceCase.Read(name), version).Model, database);
        var extracted = await ConvergenceHarness.ReadAsync(database);
        await using var copy = await postgres.CreateDatabaseAsync(version, cancellationToken: token);

        await ConvergenceHarness.PublishAsync(extracted, copy);

        (await ConvergenceHarness.CompareAsync(extracted, copy)).Differences.Should().BeEmpty();
        (await ConvergenceHarness.PublishAsync(extracted, copy)).Should().EndWith("-- Steps: 0\n");
    }

    [Theory, IntegrationTest]
    [MemberData(nameof(ConvergenceCase.AllMutations), MemberType = typeof(ConvergenceCase))]
    public async Task A_change_of_a_project_can_be_published(string name, int version)
    {
        report.Start($"{name} (mutation)", version);
        var (before, after) = ConvergenceCase.ReadMutation(name);
        var project = ConvergenceHarness.Compile(after, version);
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await ConvergenceHarness.PublishAsync(ConvergenceHarness.Compile(before, version).Model, database);

        var script = await ConvergenceHarness.PublishAsync(project.Model, database);

        var result = await ConvergenceHarness.CompareAsync(project.Model, database);
        report.Add($"{name} (mutation)", version, result);
        result.Differences.Should().BeEmpty("{0}", script);
        script.Should().NotEndWith("-- Steps: 0\n", "a mutation changes something");
        (await ConvergenceHarness.PublishAsync(project.Model, database)).Should().EndWith("-- Steps: 0\n");
    }

    [Theory, IntegrationTest]
    [MemberData(nameof(ConvergenceCase.AllMutations), MemberType = typeof(ConvergenceCase))]
    public async Task A_change_can_be_published_one_difference_at_a_time(string name, int version)
    {
        var (before, after) = ConvergenceCase.ReadMutation(name);
        var project = ConvergenceHarness.Compile(after, version);
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await ConvergenceHarness.PublishAsync(ConvergenceHarness.Compile(before, version).Model, database);

        // The first deployment leaves one out, and the others only have one. The last ones need the others most.
        var isFirst = true;
        var done = new HashSet<string>();
        var scripts = new List<string>();
        for (var isFinished = false; !isFinished;)
        {
            scripts.Add(await ConvergenceHarness.PublishAsync(project.Model, database, select: comparison =>
            {
                isFinished = comparison.Differences.IsEmpty;
                if (isFinished)
                {
                    return DifferenceSelection.All;
                }

                var id = comparison.Differences[isFirst ? 0 : ^1].Id;
                (isFirst || done.Add(id)).Should().BeTrue("{0} was deployed in\n{1}", comparison.Differences[^1], string.Join('\n', scripts));
                var selection = isFirst ? new DifferenceSelection([], [id]) : new DifferenceSelection([id], []);
                isFirst = false;
                return selection;
            }));
        }

        (await ConvergenceHarness.CompareAsync(project.Model, database)).Differences.Should().BeEmpty();
    }

    [Theory, IntegrationTest, PostgresVersionData]
    public async Task The_harness_sees_a_difference(int version)
    {
        var project = ConvergenceHarness.Compile(Case("CREATE SCHEMA app;"), version);
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await database.ExecuteAsync("CREATE SCHEMA app; COMMENT ON SCHEMA app IS 'x'; CREATE SCHEMA other", TestContext.Current.CancellationToken);

        var result = await ConvergenceHarness.CompareAsync(project.Model, database);

        result.Differences.Should().Equal(
            "project to database: The schema app is different. comment:  | x", "project to database: The schema other is only in the target.",
            "database to project: The schema app is different. comment: x |", "database to project: The schema other is missing from the target.");
    }

    [Fact, UnitTest]
    public void Statements_are_in_the_order_of_dependencies()
    {
        var convergenceCase = Case("""
            COMMENT ON EXTENSION citext IS 'é';
            CREATE EXTENSION citext SCHEMA app; CREATE SCHEMA public;
            COMMENT ON SCHEMA app IS 'x';
            CREATE SCHEMA app;
            """);

        ConvergenceHarness.Statements(convergenceCase, ConvergenceHarness.Compile(convergenceCase, PostgresVersions.Default)).Should().Equal(
            "CREATE SCHEMA app", "CREATE EXTENSION citext SCHEMA app", "COMMENT ON EXTENSION citext IS 'é'", "COMMENT ON SCHEMA app IS 'x'");
    }

    [Fact, UnitTest]
    public void The_report_has_every_case()
    {
        // Not the report of the run: this one is never written.
        var example = new ConvergenceReport();
        example.Start("b", 18);
        example.Start("a", 18);
        example.Add("a", 18, new([], 2, [], []));
        example.Add("a", 17, new(["x"], 0, [], []));

        example.ToString().Should().Be("""
            | Case | PostgreSQL | False differences | Unverifiable |
            |---|---|---|---|
            | a | 17 | 1 | 0 |
            | a | 18 | 0 | 2 |
            | b | 18 | did not finish |  |

            """);
    }

    private static ConvergenceCase Case(string script) => new("example", [KeyValuePair.Create("a.sql", SourceText.From(script))]);
}
