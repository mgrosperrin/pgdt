using System.Collections.Immutable;
using System.Text;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Database;
using PGDT.Package;
using PGDT.TestKit.ToyKinds;

namespace PGDT.Deployment.Tests;

[IntegrationTest]
public sealed class DeploymentExecutorTests(PostgresFixture postgres)
{
    private static readonly ElementId T = Toy.Table("public", "t");

    [Theory, PostgresVersionData]
    public async Task Everything_runs_or_nothing_does(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);

        var (code, steps) = await RunAsync(database, OptionSet.Default, [Make("CREATE TABLE a ()"), Make("CREATE TABLE b ()"), Make("SELECT 1/0")], ["CREATE TABLE before ()"]);

        code.Should().StartWith("pgdt: error PGDT4010: Step 4 of 4 (").And.Contain("division by zero").And.Contain("Nothing was changed.");
        steps.Should().Equal(0, 1, 2, 3, 4);
        (await TablesAsync(database)).Should().Be("");

        (code, _) = await RunAsync(database, OptionSet.Default, [Make("CREATE TABLE a ()"), Make("CREATE TABLE b ()")], ["CREATE TABLE before ()"]);
        (code, await TablesAsync(database)).Should().Be(("", "a,b,before"));
    }

    [Theory, PostgresVersionData]
    public async Task The_user_can_ask_for_several_transactions(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);

        // Each step alone, but all of it.
        var (code, _) = await RunAsync(database, OptionSet.Default.With(DeploymentOptions.TransactionMode, TransactionMode.PerBatch), [Make("CREATE TABLE a ()")], ["CREATE TABLE b (); SELECT 1/0"]);
        code.Should().Contain("Step 1 of 2").And.Contain("Nothing was changed.");
        (code, _) = await RunAsync(database, OptionSet.Default.With(DeploymentOptions.TransactionMode, TransactionMode.PerBatch), [Make("CREATE TABLE a ()"), Make("SELECT 1/0")], []);
        code.Should().Contain("Step 2 of 2").And.Contain("The changes up to step 1 stay applied.");
        (await TablesAsync(database)).Should().Be("a");

        // Not even that.
        (code, _) = await RunAsync(database, OptionSet.Default.With(DeploymentOptions.TransactionMode, TransactionMode.None), [], ["CREATE TABLE b (); SELECT 1/0"]);
        code.Should().Contain("Step 1 of 1").And.Contain("This step does not run in a transaction");
        (await TablesAsync(database)).Should().Be("a,b");
    }

    [Theory, PostgresVersionData]
    public async Task Some_statements_run_outside_a_transaction(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        ImmutableArray<Operation> operations = [Make("CREATE TABLE a (id int)"), Make("CREATE INDEX CONCURRENTLY i ON a (id)") with { NonTransactional = true }, Make("CREATE TABLE b ()"), Make("SELECT 1/0")];

        // A trial says what it cannot try, and stops at the same error.
        var (code, _) = await RunAsync(database, OptionSet.Default, operations, [], isTrial: true);
        code.Should().Contain("pgdt: warning PGDT4011: Step 2 was not tried").And.Contain("PGDT4010: Step 4 of 4");
        (await TablesAsync(database)).Should().Be("");

        (code, _) = await RunAsync(database, OptionSet.Default, operations, []);
        code.Should().Contain("Step 4 of 4").And.Contain("The changes up to step 2 stay applied.");
        (await TablesAsync(database)).Should().Be("a");
        (await database.ScalarAsync<bool>("SELECT indisvalid FROM pg_index WHERE indexrelid = 'i'::regclass", Token)).Should().BeTrue();
    }

    [Theory, PostgresVersionData]
    public async Task A_trial_changes_nothing(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);

        var (code, steps) = await RunAsync(database, OptionSet.Default, [Make("CREATE TABLE a ()"), Make("CREATE TABLE b (LIKE a)")], ["CREATE TABLE before ()"], isTrial: true);

        code.Should().Be("");
        steps.Should().Equal(0, 1, 2, 3);
        (await TablesAsync(database)).Should().Be("");
    }

    [Theory, PostgresVersionData]
    public async Task Data_that_is_there_is_not_destroyed(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("CREATE TABLE t (id int); INSERT INTO t VALUES (1)", Token);
        var drop = new Operation(T, OperationKind.Drop, "DROP TABLE public.t", DeploymentMessages.StepSettings())
        {
            DataLoss = DeploymentMessages.PreflightDataLoss(),
            DataLossCondition = "EXISTS (SELECT FROM public.t)",
            DataLossTables = [new("public", "t")],
        };

        // Before anything runs, and again in the script, which can run later and elsewhere.
        (await CheckAsync()).Should().StartWith("pgdt: error PGDT4002: ");
        var (code, _) = await RunAsync(database, OptionSet.Default, [drop], []);
        code.Should().Contain("error PGDT4002").And.Contain("Nothing was changed.");
        (await TablesAsync(database)).Should().Be("t");

        // A script that runs before can save the data.
        (await CheckAsync(hasScripts: true)).Should().Be("");
        (await RunAsync(database, OptionSet.Default, [drop, Make("CREATE TABLE t (id int)")], ["CREATE TABLE saved AS TABLE t; DELETE FROM t"])).Code.Should().Be("");
        (await database.ScalarAsync<int>("SELECT id FROM saved", Token)).Should().Be(1);

        // It can also add some.
        (await RunAsync(database, OptionSet.Default, [drop], ["INSERT INTO t VALUES (2)"])).Code.Should().Contain("error PGDT4002").And.Contain("Nothing was changed.");
        var perBatch = OptionSet.Default.With(DeploymentOptions.TransactionMode, TransactionMode.PerBatch);
        (await RunAsync(database, perBatch, [drop], ["INSERT INTO t VALUES (2)"])).Code.Should().Contain("error PGDT4002").And.Contain("The changes up to step 1 stay applied.");
        (await TablesAsync(database)).Should().Be("saved,t");
        await database.ExecuteAsync("DROP TABLE saved", Token);

        // An empty table is not data.
        await database.ExecuteAsync("CREATE TABLE copy AS TABLE t; DELETE FROM t", Token);
        (await CheckAsync()).Should().Be("");
        (await RunAsync(database, OptionSet.Default, [drop], [])).Code.Should().Be("");
        await database.ExecuteAsync("ALTER TABLE copy RENAME TO t", Token);

        // The user accepts it.
        var accepted = OptionSet.Default.With(DeploymentOptions.BlockOnPossibleDataLoss, false);
        (await RunAsync(database, accepted, [drop], [])).Code.Should().Be("");
        (await TablesAsync(database)).Should().Be("");

        async Task<string> CheckAsync(bool hasScripts = false)
        {
            await using var connection = await database.OpenConnectionAsync(Token);
            return ProductAssemblies.Render((await Preflight.RunAsync(Preflight.Checks, new(ToyProject.Kinds, Plan(OptionSet.Default, [drop]), connection, hasScripts), true, Token)).SelectMany(result => result.Diagnostics));
        }
    }

    [Theory, PostgresVersionData]
    public async Task Roles_must_exist(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        var operation = Make("CREATE TABLE a ()") with { Roles = ["postgres", "no 'such' role", "nor this"] };

        var (code, _) = await RunAsync(database, OptionSet.Default, [operation], []);
        code.Should().Contain("PGDT never creates a role: no 'such' role, nor this");
        (await TablesAsync(database)).Should().Be("");

        await using var connection = await database.OpenConnectionAsync(Token);
        var result = await Preflight.RunAsync(Preflight.Checks, new(ToyProject.Kinds, Plan(OptionSet.Default, [operation]), connection), false, Token);
        ProductAssemblies.Render(result.SelectMany(check => check.Diagnostics)).Should().Contain("The role no 'such' role does not exist").And.Contain("The role nor this does not exist").And.NotContain("postgres");
    }

    [Theory, PostgresVersionData]
    public async Task Waiting_has_a_limit(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("CREATE TABLE a (id int)", Token);
        await using var other = await database.OpenConnectionAsync(Token);
        await using var transaction = await other.BeginTransactionAsync(Token);
        await using (var command = new Npgsql.NpgsqlCommand("LOCK TABLE a", other, transaction))
        {
            await command.ExecuteNonQueryAsync(Token);
        }

        (await RunAsync(database, OptionSet.Default.With(DeploymentOptions.LockTimeout, 1), [Make("ALTER TABLE a ADD b int")], [])).Code.Should().Contain("lock timeout");
        (await RunAsync(database, OptionSet.Default.With(DeploymentOptions.StatementTimeout, 1), [Make("SELECT pg_sleep(20)")], [])).Code.Should().Contain("statement timeout");
        (await RunAsync(database, OptionSet.Default.With(DeploymentOptions.CommandTimeout, 1), [Make("SELECT pg_sleep(20)")], [])).Code.Should().Contain("PGDT4010");
    }

    [Theory, PostgresVersionData]
    public async Task Nobody_adds_data_between_the_check_and_the_change(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("CREATE TABLE t (id int)", Token);
        var drop = Make("DROP TABLE public.t") with
        {
            DataLoss = DeploymentMessages.PreflightDataLoss(),
            DataLossCondition = "EXISTS (SELECT FROM public.t)",
            DataLossTables = [new("public", "t")],
        };

        // The first operation sees who holds which lock.
        var look = Make("CREATE TABLE seen AS SELECT mode FROM pg_locks WHERE relation = 'public.t'::regclass AND pid = pg_backend_pid()");
        (await RunAsync(database, OptionSet.Default, [look, drop], [])).Code.Should().Be("");
        (await database.ScalarAsync<bool>("SELECT bool_or(mode = 'AccessExclusiveLock') FROM seen", Token)).Should().BeTrue();
    }

    [Theory, PostgresVersionData]
    public async Task Statements_with_semicolons_inside_run_in_one_piece(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        string[] scripts =
        [
            "CREATE TABLE t (id int);",
            "CREATE FUNCTION f() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT 1; SELECT 2; END;",
            "CREATE OR REPLACE PROCEDURE p(x int) LANGUAGE sql BEGIN ATOMIC INSERT INTO t VALUES (x); INSERT INTO t VALUES (x + 1); END",
            "CREATE RULE r AS ON DELETE TO t DO ALSO (SELECT 1; SELECT 2)",
            "CREATE FUNCTION g() RETURNS text LANGUAGE plpgsql AS $$ BEGIN RETURN ';'; END $$; CALL p(1)",
        ];

        (await RunAsync(database, OptionSet.Default, [], scripts)).Code.Should().Be("");

        (await database.ScalarAsync<long>("SELECT f() + count(*) FROM t", Token)).Should().Be(4);
    }

    [Theory, PostgresVersionData]
    public async Task A_step_outside_a_transaction_can_be_applied_in_part(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        var none = OptionSet.Default.With(DeploymentOptions.TransactionMode, TransactionMode.None);

        var (code, _) = await RunAsync(database, none, [], ["DO $$ BEGIN CREATE TABLE kept (); COMMIT; RAISE 'boom'; END $$"]);

        code.Should().Contain("boom. This step does not run in a transaction");
        (await TablesAsync(database)).Should().Be("kept");
    }

    [Theory, PostgresVersionData]
    public async Task Stopping_says_what_stays(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(Token);
        source.CancelAfter(TimeSpan.FromSeconds(2));
        var perBatch = OptionSet.Default.With(DeploymentOptions.TransactionMode, TransactionMode.PerBatch);

        var (code, _) = await RunAsync(database, perBatch, [Make("CREATE TABLE a ()"), Make("SELECT pg_sleep(60)")], [], token: source.Token);

        code.Should().Contain("PGDT4010: Step 2 of 2").And.Contain("you stopped the deployment. The changes up to step 1 stay applied.");
        (await TablesAsync(database)).Should().Be("a");
    }

    /// <summary>At each step, the connection breaks or someone stops the deployment.</summary>
    [Theory, PostgresVersionData]
    public async Task What_stops_a_deployment_never_leaves_a_part_of_it(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("CREATE TABLE t (id int, name text); INSERT INTO t VALUES (1, 'kept')", Token);
        ImmutableArray<Operation> operations =
        [
            Make("CREATE TABLE a (id int)"), Make("ALTER TABLE t DROP COLUMN name"), Make("INSERT INTO a SELECT generate_series(1, 1000)"),
            Make("CREATE INDEX i ON a (id)"), Make("CREATE VIEW v AS SELECT id FROM a"),
        ];
        var plan = Plan(OptionSet.Default, operations);
        for (var number = 1; number <= operations.Length; number++)
        {
            foreach (var isBroken in new[] { true, false })
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
                var diagnostics = new DiagnosticBag();
                var script = DeploymentScript.Create(plan, new ScriptContent("1.0.0", new("Shop", 18, "1.0.0"), new("db", 18)), ProductAssemblies.Messages, diagnostics)!;
                await using var target = DatabaseConnection.Create(database.ConnectionString, null, _ => null, diagnostics)!;
                await using var connection = await target.OpenAsync(diagnostics, Token);
                await using var other = await database.OpenConnectionAsync(Token);

                var succeeded = await DeploymentExecutor.RunAsync(target, connection!, script, OptionSet.Default, isTrial: false, Interrupt, diagnostics, stop.Token);

                succeeded.Should().BeFalse();
                ProductAssemblies.Render(diagnostics.ToImmutable()).Should().Contain($"PGDT4010: Step {number} of 5").And.Contain("Nothing was changed.");
                (await TablesAsync(database)).Should().Be("t");
                (await database.ScalarAsync<string>("SELECT name FROM t", Token)).Should().Be("kept");
                (await database.ScalarAsync<long>("SELECT count(*) FROM pg_locks WHERE relation = 't'::regclass AND pid <> pg_backend_pid()", Token)).Should().Be(0);

                void Interrupt(DeploymentProgress progress)
                {
                    if (progress.Step.Number != number)
                    {
                        return;
                    }

                    if (!isBroken)
                    {
                        stop.Cancel();
                        return;
                    }

                    using var command = new Npgsql.NpgsqlCommand($"SELECT pg_terminate_backend({connection!.ProcessID}, 5000)", other);
                    command.ExecuteScalar().Should().Be(true);
                }
            }
        }

        // The same deployment then runs as if nothing had happened.
        (await RunAsync(database, OptionSet.Default, operations, [])).Code.Should().Be("");
        (await TablesAsync(database)).Should().Be("a,t");
    }

    [Theory, PostgresVersionData]
    public async Task Values_of_variables_are_not_shown(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        foreach (var script in new[] { "SELECT '${Pwd}'::int", "SELECT ${Pwd}", "DO $$ BEGIN RAISE 'no ${Pwd}'; END $$" })
        {
            var (code, _) = await RunAsync(database, OptionSet.Default, [], [script], variables: new() { ["Pwd"] = "hunter2 secret" });
            code.Should().Contain("PGDT4010").And.Contain("***").And.NotContain("hunter2").And.NotContain("secret");
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Operation Make(string sql) => new(T, OperationKind.Create, sql, DeploymentMessages.StepSettings());

    private static DeploymentPlan Plan(OptionSet options, ImmutableArray<Operation> operations) =>
        DeploymentPlanner.Plan(ToyProject.Kinds, ModelComparer.Compare(ToyProject.Kinds, Model.Empty, Model.Empty, options), 18) with { Operations = operations };

    private static async Task<string?> TablesAsync(PostgresDatabase database) =>
        await database.ScalarAsync<string>("SELECT coalesce(string_agg(relname, ',' ORDER BY relname), '') FROM pg_class WHERE relkind = 'r' AND relnamespace = 'public'::regnamespace", Token);

    private static async Task<(string Code, List<int> Steps)> RunAsync(PostgresDatabase database, OptionSet options, ImmutableArray<Operation> operations, string[] before, bool isTrial = false,
        Dictionary<string, string>? variables = null, CancellationToken? token = null)
    {
        var diagnostics = new DiagnosticBag();
        var content = new ScriptContent("1.0.0", new("Shop", 18, "1.0.0"), new("db", 18))
        {
            PreDeploymentScripts = [.. before.Select(text => new PackageFile("before.sql", Encoding.UTF8.GetBytes(text)))],
            IsTrial = isTrial,
            Variables = (variables ?? []).ToImmutableSortedDictionary(StringComparer.Ordinal),
        };
        var script = DeploymentScript.Create(Plan(options, operations), content, ProductAssemblies.Messages, diagnostics)!;
        await using var target = DatabaseConnection.Create(database.ConnectionString, null, _ => null, diagnostics)!;
        await using var connection = await target.OpenAsync(diagnostics, Token);
        var steps = new List<int>();
        var succeeded = await DeploymentExecutor.RunAsync(target, connection!, script, options, isTrial, progress => steps.Add(progress.Step.Number), diagnostics, token ?? Token);
        succeeded.Should().Be(!diagnostics.ToImmutable().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        // Nothing stays open.
        await using var check = new Npgsql.NpgsqlCommand("SELECT pg_current_xact_id_if_assigned() IS NULL", connection);
        (await check.ExecuteScalarAsync(Token)).Should().Be(true);
        return (ProductAssemblies.Render(diagnostics.ToImmutable()), steps.Distinct().ToList());
    }
}
