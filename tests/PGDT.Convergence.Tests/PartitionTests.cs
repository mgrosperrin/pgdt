using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Database;
using PGDT.Deployment;
using PGDT.Elements;
using PGDT.Elements.Constraints;
using PGDT.Elements.Indexes;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

/// <summary>What the cases and the mutations cannot say about partitions, inheritance and storage.</summary>
[IntegrationTest]
public class PartitionTests(PostgresFixture postgres)
{
    private const string Table = "CREATE TABLE p (a int NOT NULL, b text, CONSTRAINT positive CHECK (a >= 0), PRIMARY KEY (a)) PARTITION BY RANGE (a); CREATE INDEX p_b ON p (b); ";
    private const string First = "CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (10); ";
    private const string Second = "CREATE TABLE p2 PARTITION OF p FOR VALUES FROM (10) TO (20); ";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory, PostgresVersionData]
    public async Task What_a_partition_gets_from_its_table_is_not_an_element(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync(Table + "CREATE TABLE f (a int REFERENCES p); " + First + """
            CREATE TABLE p2 PARTITION OF p FOR VALUES FROM (10) TO (20) PARTITION BY LIST (a); CREATE TABLE p21 PARTITION OF p2 DEFAULT;
            CREATE INDEX own ON p21 (a, b); ALTER TABLE p21 ADD CONSTRAINT own_check CHECK (b <> '');
            CREATE TABLE parent (a int CHECK (a > 0)); CREATE TABLE child () INHERITS (parent);
            """, Token);

        var problems = new DiagnosticBag();
        await using var connection = DatabaseConnection.Create(database.ConnectionString, null, _ => null, problems);
        var model = (await DatabaseReader.ReadAsync(connection!, ElementKinds.All, DatabaseReadOptions.All, problems, Token))!.Model;

        model.Elements.SelectMany(element => element.SelfAndDescendants()).Where(element => element.Id.Kind is IndexKind.KindId or ConstraintKind.KindId)
            .Select(element => element.Id.Name.ToString()).Should().BeEquivalentTo(
                "public.p.positive", "public.p.p_pkey", "public.p.p_b", "public.f.f_a_fkey", "public.p21.own", "public.p21.own_check", "public.parent.parent_a_check");
        ProductAssemblies.Render(problems.ToImmutable()).Should().BeEmpty("they are not reported as unknown either");
    }

    [Theory, PostgresVersionData]
    public async Task A_new_partition_only_creates_itself(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Table + First);
        await database.ExecuteAsync("INSERT INTO p VALUES (1, 'x')", Token);

        var script = await PublishAsync(database, version, Table + First + Second);

        StatementsOf(script).Should().Equal("CREATE TABLE \"public\".\"p2\" PARTITION OF \"public\".\"p\" FOR VALUES FROM (10) TO (20)");
        (await database.ScalarAsync<long>("SELECT count(*) FROM pg_index WHERE indrelid = 'p2'::regclass", Token)).Should().Be(2);
    }

    [Theory, PostgresVersionData]
    public async Task A_partition_leaves_and_comes_back_with_its_rows(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Table + First + Second);
        await database.ExecuteAsync("INSERT INTO p SELECT i, 'v' || i FROM generate_series(0, 19) i", Token);
        const string Alone = "CREATE TABLE p2 (a int NOT NULL, b text);";

        var script = await PublishAsync(database, version, Table + First + Alone);

        script.Should().Contain("DETACH PARTITION").And.NotContain("DROP TABLE");
        (await CountsAsync()).Should().Be("10 10");
        await ShouldBeAsync(database, version, Table + First + Alone);

        script = await PublishAsync(database, version, Table + First + Second);

        script.Should().Contain("ATTACH PARTITION").And.NotContain("DROP TABLE");
        (await CountsAsync()).Should().Be("20 10");
        await ShouldBeAsync(database, version, Table + First + Second);

        Task<string?> CountsAsync() => database.ScalarAsync<string>("SELECT (SELECT count(*) FROM p) || ' ' || (SELECT count(*) FROM p2)", Token);
    }

    [Theory, PostgresVersionData]
    public async Task Other_bounds_keep_the_rows_and_the_indexes(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Table + First + Second);
        await database.ExecuteAsync("INSERT INTO p SELECT i, 'v' || i FROM generate_series(0, 14) i", Token);
        var index = await database.ScalarAsync<uint>("SELECT 'p2_b_idx'::regclass::oid", Token);
        const string Wider = "CREATE TABLE p2 PARTITION OF p FOR VALUES FROM (10) TO (100); ";

        await PublishAsync(database, version, Table + First + Wider);

        await ShouldBeAsync(database, version, Table + First + Wider);
        (await database.ScalarAsync<long>("SELECT count(*) FROM p", Token)).Should().Be(15);
        (await database.ScalarAsync<uint>("SELECT 'p2_b_idx'::regclass::oid", Token)).Should().Be(index, "nothing builds it again");
    }

    [Theory, PostgresVersionData]
    public async Task Rows_out_of_the_new_bounds_stop_the_publish(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Table + First + Second);
        await database.ExecuteAsync("INSERT INTO p VALUES (15, 'x')", Token);
        const string Smaller = "CREATE TABLE p2 PARTITION OF p FOR VALUES FROM (10) TO (12); ";

        var publish = () => PublishAsync(database, version, Table + First + Smaller);

        await publish.Should().ThrowAsync<Exception>().WithMessage("*PGDT4010*Nothing was changed*");
        await ShouldBeAsync(database, version, Table + First + Second);
        (await RisksAsync(database, version, Table + First + Smaller)).Should().Contain("The deployment stops when public.p2 has rows outside its new bound.");
        (await RisksAsync(database, version, Table + First + Second)).Should().BeEmpty();
    }

    [Theory, PostgresVersionData]
    public async Task A_partition_beside_the_default_one_says_what_can_stop_it(int version)
    {
        const string Rest = "CREATE TABLE rest PARTITION OF p DEFAULT; ";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Table + Rest);
        await database.ExecuteAsync("INSERT INTO p VALUES (15, 'x')", Token);

        (await PublishAsync(database, version, Table + Rest + First)).Should().Contain("PostgreSQL reads the default partition of public.p");
        (await RisksAsync(database, version, Table + Rest + First + Second)).Should().Contain("The deployment stops when the default partition of public.p has rows that belong to public.p2.");
        var publish = () => PublishAsync(database, version, Table + Rest + First + Second);

        await publish.Should().ThrowAsync<Exception>().WithMessage("*PGDT4010*");
        (await database.ScalarAsync<long>("SELECT count(*) FROM p", Token)).Should().Be(1);
    }

    [Theory, PostgresVersionData]
    public async Task Two_partitions_exchange_their_bounds(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Table + First + Second);
        const string Exchanged = "CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (10) TO (20); CREATE TABLE p2 PARTITION OF p FOR VALUES FROM (0) TO (10); ";

        await PublishAsync(database, version, Table + Exchanged);

        await ShouldBeAsync(database, version, Table + Exchanged);
    }

    [Theory, PostgresVersionData]
    public async Task A_table_that_stops_to_inherit_keeps_its_rows(int version)
    {
        const string Parent = "CREATE TABLE parent (a int, b text, CONSTRAINT c CHECK (a > 0)); ";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Parent + "CREATE TABLE child (d int) INHERITS (parent);");
        await database.ExecuteAsync("INSERT INTO child VALUES (1, 'x', 2)", Token);

        await PublishAsync(database, version, Parent + "CREATE TABLE child (a int, b text, d int);");
        await ShouldBeAsync(database, version, Parent + "CREATE TABLE child (a int, b text, d int);");
        (await database.ScalarAsync<string>("SELECT (SELECT count(*) FROM parent) || ' ' || (SELECT count(*) FROM child)", Token)).Should().Be("0 1");

        await PublishAsync(database, version, Parent + "CREATE TABLE child (d int) INHERITS (parent);");
        await ShouldBeAsync(database, version, Parent + "CREATE TABLE child (d int) INHERITS (parent);");
        (await database.ScalarAsync<string>("SELECT (SELECT count(*) FROM parent) || ' ' || (SELECT count(*) FROM child)", Token)).Should().Be("1 1");
    }

    [Theory, PostgresVersionData]
    public async Task Rows_of_partitions_that_go_are_a_data_loss(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Table + First + Second);
        await database.ExecuteAsync("INSERT INTO p VALUES (15, 'x')", Token);

        // The project keeps the partition that has rows.
        var script = await ConvergenceHarness.PublishAsync(
            Compile(version, "CREATE TABLE p2 (a int NOT NULL, b text);"), database, options => options.With(DeploymentOptions.BlockOnPossibleDataLoss, true));

        script.Should().Contain("EXISTS (SELECT FROM \"public\".\"p1\")").And.NotContain("EXISTS (SELECT FROM \"public\".\"p2\")");
        (await database.ScalarAsync<long>("SELECT count(*) FROM p2", Token)).Should().Be(1);
    }

    [Theory, PostgresVersionData]
    public async Task A_column_changes_in_all_the_partitions(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await PublishAsync(database, version, Table + First + Second);
        await database.ExecuteAsync("INSERT INTO p VALUES (1, 'x'), (11, 'y')", Token);
        var wider = Table.Replace("a int NOT NULL, b text", "a int NOT NULL, b varchar(9) DEFAULT 'z', c date", StringComparison.Ordinal);

        var script = await PublishAsync(database, version, wider + First + Second);

        script.Should().NotContain("\"p1\"").And.NotContain("\"p2\"");
        await ShouldBeAsync(database, version, wider + First + Second);
        (await database.ScalarAsync<string>("SELECT string_agg(b, '' ORDER BY a) FROM p", Token)).Should().Be("xy");
    }

    private static IEnumerable<string> StatementsOf(string script) => Parsing.PostgresSqlParser.Instance.ParseScript(SourceText.From(script)).Statements.Select(statement => statement.Text)
        .Where(text => !text.StartsWith("SET ", StringComparison.Ordinal) && text is not ("BEGIN" or "COMMIT"));

    private static Model Compile(int version, string script) =>
        ConvergenceHarness.Compile(new ConvergenceCase("x", [KeyValuePair.Create("a.sql", SourceText.From(script))]), version).Model;

    private static Task<string> PublishAsync(PostgresDatabase database, int version, string script) => ConvergenceHarness.PublishAsync(Compile(version, script), database);

    private static async Task ShouldBeAsync(PostgresDatabase database, int version, string script) =>
        (await ConvergenceHarness.CompareAsync(Compile(version, script), database)).Differences.Should().BeEmpty();

    private static async Task<string> RisksAsync(PostgresDatabase database, int version, string script)
    {
        var problems = new DiagnosticBag();
        await using var connection = DatabaseConnection.Create(database.ConnectionString, null, _ => null, problems);
        var target = (await DatabaseReader.ReadAsync(connection!, ElementKinds.All, DatabaseReadOptions.All, problems, Token))!.Model;
        return string.Join("\n", ModelComparer.Compare(ElementKinds.All, Compile(version, script), target).Differences.SelectMany(difference => difference.Risks).Select(risk => ProductAssemblies.Render(risk.Description)));
    }
}
