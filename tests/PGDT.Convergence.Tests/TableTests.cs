using PGDT.Core.Diagnostics;
using PGDT.Database;
using PGDT.Elements;
using PGDT.Elements.Tables;

namespace PGDT.Convergence.Tests;

/// <summary>What happens to the data and to what PGDT does not read, which the comparison of two Models cannot show.</summary>
[IntegrationTest]
public class TableTests(PostgresFixture postgres)
{
    [Theory, PostgresVersionData]
    public async Task A_default_value_that_nobody_can_compare_is_set_again(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await PublishAsync(database, version, "CREATE TABLE t (a timestamptz DEFAULT '2020-01-01', b int);");

        var script = await PublishAsync(database, version, "CREATE TABLE t (a timestamptz DEFAULT '2021-01-01', b int);");

        script.Should().Contain("ALTER COLUMN \"a\" SET DEFAULT '2021-01-01'").And.Contain("-- Steps: 1\n");
        (await database.ScalarAsync<bool>("INSERT INTO t (b) VALUES (1) RETURNING a = '2021-01-01'", TestContext.Current.CancellationToken)).Should().BeTrue();
    }

    [Theory, PostgresVersionData]
    public async Task A_sequence_survives_the_column_that_it_belongs_to(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await PublishAsync(database, version, "CREATE TABLE t (a int, id int); CREATE SEQUENCE s OWNED BY t.id;");
        await database.ExecuteAsync("SELECT setval('s', 41)", TestContext.Current.CancellationToken);

        await PublishAsync(database, version, "CREATE TABLE t (a int, id int GENERATED ALWAYS AS (a) STORED); CREATE SEQUENCE s OWNED BY t.id;");

        (await database.ScalarAsync<long>("SELECT nextval('s')", TestContext.Current.CancellationToken)).Should().Be(42);
    }

    [Theory, PostgresVersionData]
    public async Task A_sequence_of_something_that_is_not_read_is_not_read_either(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await database.ExecuteAsync("""
            CREATE FOREIGN DATA WRAPPER w; CREATE SERVER s FOREIGN DATA WRAPPER w;
            CREATE FOREIGN TABLE p (id serial, d int) SERVER s;
            CREATE FOREIGN TABLE q (a int) SERVER s; CREATE SEQUENCE s OWNED BY q.a;
            """, TestContext.Current.CancellationToken);

        var problems = new DiagnosticBag();
        await using var connection = DatabaseConnection.Create(database.ConnectionString, null, _ => null, problems);
        var result = await DatabaseReader.ReadAsync(connection!, ElementKinds.All, DatabaseReadOptions.All, problems, TestContext.Current.CancellationToken);

        result!.Model.Elements.Select(element => element.Id.Kind).Should().NotContain("sequence");
        problems.ToImmutable().Select(problem => problem.Code).Distinct().Should().Equal("PGDT0014");
    }

    [Theory, PostgresVersionData]
    public async Task A_copy_of_a_table_is_the_one_of_postgresql(int version)
    {
        // In this order: PostgreSQL copies the comments that it knows.
        const string Script = """
            CREATE TABLE t (id serial PRIMARY KEY, code text UNIQUE, a int CONSTRAINT positive CHECK (t.a > 0), CHECK (a < 9), twice int GENERATED ALWAYS AS (t.a * 2) STORED);
            COMMENT ON TABLE t IS 'not copied'; COMMENT ON COLUMN t.code IS 'code'; COMMENT ON CONSTRAINT positive ON t IS 'positive'; COMMENT ON CONSTRAINT t_pkey ON t IS 'not copied';
            CREATE INDEX t_twice ON t (twice DESC) WHERE a > 1; CREATE UNIQUE INDEX ON t (lower(code), a) WITH (fillfactor = 70); COMMENT ON INDEX t_twice IS 'twice';
            CREATE TABLE every (LIKE t INCLUDING ALL); CREATE TABLE comments (LIKE t INCLUDING COMMENTS); CREATE TABLE nothing (LIKE t);
            CREATE TABLE again (x int, LIKE every INCLUDING ALL EXCLUDING CONSTRAINTS, y int);
            COMMENT ON COLUMN again.code IS 'another';
            """;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await database.ExecuteAsync(Script, TestContext.Current.CancellationToken);

        var project = ConvergenceHarness.Compile(new ConvergenceCase("x", [KeyValuePair.Create("a.sql", Text.SourceText.From(Script))]), version).Model;

        (await ConvergenceHarness.CompareAsync(project, database)).Differences.Should().BeEmpty();
        project.Find(ColumnKind.IdOf(new("public", "again"), "y"))!.Get(ColumnKind.Position).Should().Be(7);
    }

    [Theory, PostgresVersionData]
    public async Task A_change_of_constraints_keeps_the_rows(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await PublishAsync(database, version, """
            CREATE TABLE customer (id int PRIMARY KEY, code text UNIQUE, name text);
            CREATE TABLE "order" (id int PRIMARY KEY, customer text REFERENCES customer (code), total numeric CHECK (total > 0), state text DEFAULT 'new' CHECK (state IN ('new', 'sent')));
            """);
        await database.ExecuteAsync("INSERT INTO customer SELECT i, 'c' || i, 'n' || i FROM generate_series(1, 50) i; INSERT INTO \"order\" SELECT i, 'c' || (i % 50 + 1), i, 'sent' FROM generate_series(1, 200) i", TestContext.Current.CancellationToken);

        // The key that the foreign key uses changes, and so do the type of a column and its check.
        await PublishAsync(database, version, """
            CREATE TABLE customer (id int, code text NOT NULL, name text, CONSTRAINT customer_pkey PRIMARY KEY (code), CONSTRAINT customer_id UNIQUE (id));
            CREATE TABLE "order" (
                id bigint, customer text NOT NULL REFERENCES customer ON DELETE CASCADE, total numeric(12,2) NOT NULL CONSTRAINT total CHECK (total >= 0),
                state varchar(20) DEFAULT 'new' CHECK (state IN ('new', 'sent', 'paid')), CONSTRAINT order_pkey PRIMARY KEY (id));
            """);

        (await database.ScalarAsync<string>("SELECT concat_ws(' ', count(*), sum(total), max(state), count(DISTINCT customer)) FROM \"order\"", TestContext.Current.CancellationToken))
            .Should().Be("200 20100.00 sent 50");
        await database.ExecuteAsync("INSERT INTO \"order\" VALUES (201, 'c1', 0, 'paid'); DELETE FROM customer WHERE id = 1", TestContext.Current.CancellationToken);
        (await database.ScalarAsync<long>("SELECT count(*) FROM \"order\"", TestContext.Current.CancellationToken)).Should().Be(196);
    }

    [Theory, PostgresVersionData]
    public async Task A_foreign_key_to_something_that_is_not_read_is_not_dropped(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await database.ExecuteAsync("CREATE EXTENSION hstore; CREATE TABLE parts (a int PRIMARY KEY); ALTER EXTENSION hstore ADD TABLE parts; CREATE TABLE t (a int REFERENCES parts)", TestContext.Current.CancellationToken);

        var problems = new DiagnosticBag();
        await using var connection = DatabaseConnection.Create(database.ConnectionString, null, _ => null, problems);
        var result = await DatabaseReader.ReadAsync(connection!, ElementKinds.All, DatabaseReadOptions.All, problems, TestContext.Current.CancellationToken);

        // A deployment only drops what is in the Model.
        result!.Model.Elements.SelectMany(element => element.SelfAndDescendants()).Should().NotContain(element => element.Id.Kind == "constraint");
        problems.ToImmutable().Select(problem => problem.Code).Distinct().Should().BeEquivalentTo("PGDT0014", "PGDT0018");
    }

    [Theory, PostgresVersionData]
    public async Task Rows_that_break_a_new_constraint_stop_the_publish(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await PublishAsync(database, version, "CREATE TABLE t (a int);");
        await database.ExecuteAsync("INSERT INTO t VALUES (1), (1)", TestContext.Current.CancellationToken);

        var publish = () => PublishAsync(database, version, "CREATE TABLE t (a int UNIQUE, b int);");

        await publish.Should().ThrowAsync<Exception>().WithMessage("*PGDT4*t_a_key*");
        (await database.ScalarAsync<long>("SELECT count(*) FROM information_schema.columns WHERE table_name = 't'", TestContext.Current.CancellationToken)).Should().Be(1);
    }

    [Theory, PostgresVersionData]
    public async Task A_copy_of_a_constraint_that_was_never_checked_is_checked(int version)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync("""
            CREATE TABLE t (a int PRIMARY KEY, b int); INSERT INTO t VALUES (-1, 5); CREATE DOMAIN d AS int;
            ALTER TABLE t ADD CONSTRAINT positive CHECK (a > 0) NOT VALID, ADD CONSTRAINT other FOREIGN KEY (b) REFERENCES t NOT VALID;
            ALTER DOMAIN d ADD CONSTRAINT small CHECK (VALUE < 9) NOT VALID;
            """, token);
        var extracted = await ConvergenceHarness.ReadAsync(database);
        await using var copy = await postgres.CreateDatabaseAsync(version, cancellationToken: token);

        await ConvergenceHarness.PublishAsync(extracted, copy);

        (await copy.ScalarAsync<long>("SELECT count(*) FROM pg_constraint WHERE convalidated AND conname IN ('positive', 'other', 'small')", token)).Should().Be(3);
        (await ConvergenceHarness.PublishAsync(extracted, copy)).Should().EndWith("-- Steps: 0\n");
        (await ConvergenceHarness.PublishAsync(extracted, database)).Should().EndWith("-- Steps: 0\n");
    }

    private static Task<string> PublishAsync(PostgresDatabase database, int version, string script) =>
        ConvergenceHarness.PublishAsync(ConvergenceHarness.Compile(new ConvergenceCase("x", [KeyValuePair.Create("a.sql", Text.SourceText.From(script))]), version).Model, database);
}
