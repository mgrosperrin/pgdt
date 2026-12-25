using PGDT.Comparison;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Database;
using PGDT.Deployment;
using PGDT.Elements;
using PGDT.Elements.Security;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

/// <summary>What the cases and the mutations cannot say about owners, privileges and policies.</summary>
[IntegrationTest]
public class SecurityTests(PostgresFixture postgres)
{
    private const string EveryKind = """
        CREATE SCHEMA app; CREATE SEQUENCE app.s; CREATE TABLE app.t (id serial PRIMARY KEY, name text); CREATE VIEW app.v AS SELECT id FROM app.t; CREATE MATERIALIZED VIEW app.mv AS SELECT 1 AS a;
        CREATE FUNCTION app.f() RETURNS int LANGUAGE sql AS 'SELECT 1'; CREATE PROCEDURE app.p() LANGUAGE sql AS 'SELECT 1';
        CREATE TYPE app.e AS ENUM ('a'); CREATE TYPE app.c AS (a int); CREATE TYPE app.r AS RANGE (subtype = int4); CREATE DOMAIN app.d AS int;
        """;

    private const string OfReader = """
        SELECT concat_ws(' ', has_table_privilege('app_reader', 't', 'SELECT'), has_table_privilege('app_reader', 't', 'INSERT'), has_table_privilege('app_writer', 't', 'SELECT'))
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory, PostgresVersionData]
    public async Task Nothing_is_different_when_nobody_gave_anything(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync(EveryKind, Token);
        var project = Compile(version, EveryKind);

        var result = await ConvergenceHarness.CompareAsync(project, database);
        result.Differences.Should().BeEmpty();
        result.Unmanaged.Should().BeEmpty();
        (await ConvergenceHarness.PublishAsync(project, database, IsStrict)).Should().NotContainAny("GRANT", "REVOKE", "OWNER");
    }

    [Theory, PostgresVersionData]
    public async Task What_a_project_does_not_say_stays(int version)
    {
        const string Given = " GRANT USAGE ON SCHEMA app TO app_reader; GRANT SELECT ON app.t TO app_reader; GRANT SELECT (name) ON app.t TO app_writer; REVOKE EXECUTE ON FUNCTION app.f() FROM PUBLIC; ALTER TABLE app.t OWNER TO app_owner;"
            + " ALTER DEFAULT PRIVILEGES FOR ROLE app_owner GRANT SELECT ON TABLES TO app_reader;";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync(EveryKind + Given, Token);
        var project = Compile(version, EveryKind);

        (await ConvergenceHarness.CompareAsync(project, database)).Differences.Should().BeEmpty();
        (await ConvergenceHarness.PublishAsync(project, database)).Should().NotContainAny("GRANT", "REVOKE", "OWNER");

        // With the option, a project says all the privileges, but never that an object has no owner.
        var script = await ConvergenceHarness.PublishAsync(project, database, IsStrict);
        script.Should().ContainAll("""REVOKE USAGE ON SCHEMA "app" FROM "app_reader" CASCADE""", """REVOKE SELECT ON TABLE "app"."t" FROM "app_reader" CASCADE""", """REVOKE SELECT ("name") ON TABLE "app"."t" FROM "app_writer" CASCADE""")
            .And.ContainAll("""GRANT EXECUTE ON FUNCTION "app"."f"() TO PUBLIC""", """ALTER DEFAULT PRIVILEGES FOR ROLE "app_owner" REVOKE SELECT ON TABLES FROM "app_reader" """.TrimEnd()).And.NotContain("OWNER TO");
        (await ConvergenceHarness.PublishAsync(project, database, IsStrict)).Should().NotContainAny("GRANT", "REVOKE");
    }

    [Theory, PostgresVersionData]
    public async Task What_is_created_again_keeps_its_owner_and_its_privileges(int version)
    {
        static string Script(string type, string label) => $"""
            CREATE TYPE mood AS ENUM ('a', '{label}'); CREATE TABLE t (id int, m mood); CREATE VIEW v AS SELECT id::{type} AS id FROM t;
            CREATE FUNCTION f() RETURNS {type} LANGUAGE sql AS 'SELECT 1::{type}'; CREATE MATERIALIZED VIEW mv AS SELECT 1::{type} AS id;
            GRANT SELECT ON v TO app_reader;
            """;

        const string State = """
            SELECT string_agg(x, ' ' ORDER BY x) FROM (
                SELECT relname || ':' || relowner::regrole || ':' || relacl::text AS x FROM pg_class WHERE relname IN ('v', 'mv')
                UNION ALL SELECT proname || ':' || proowner::regrole || ':' || proacl::text FROM pg_proc WHERE proname = 'f'
                UNION ALL SELECT typname || ':' || typowner::regrole || ':' || typacl::text FROM pg_type WHERE typname = 'mood'
                UNION ALL SELECT attname || ':' || attacl::text FROM pg_attribute WHERE attrelid = 'v'::regclass AND attacl IS NOT NULL) s
            """;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync(Script("int", "b") + """
            ALTER VIEW v OWNER TO app_owner; GRANT INSERT ON v TO app_writer WITH GRANT OPTION; GRANT UPDATE (id) ON v TO app_reader; ALTER MATERIALIZED VIEW mv OWNER TO app_owner; GRANT SELECT ON mv TO PUBLIC;
            ALTER FUNCTION f() OWNER TO app_owner; REVOKE EXECUTE ON FUNCTION f() FROM PUBLIC; GRANT EXECUTE ON FUNCTION f() TO app_reader;
            ALTER TYPE mood OWNER TO app_owner; REVOKE USAGE ON TYPE mood FROM PUBLIC; GRANT USAGE ON TYPE mood TO app_writer;
            """, Token);
        var before = await database.ScalarAsync<string>(State, Token);

        var script = await ConvergenceHarness.PublishAsync(Compile(version, Script("bigint", "c")), database);

        script.Should().ContainAll("DROP VIEW", "DROP MATERIALIZED VIEW", "DROP FUNCTION", "CREATE TYPE");
        (await database.ScalarAsync<string>(State, Token)).Should().Be(before);
    }

    [Theory, PostgresVersionData]
    public async Task What_a_role_gave_goes_with_its_own_privilege(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("""
            CREATE TABLE t (id int); GRANT SELECT ON t TO app_reader WITH GRANT OPTION; GRANT INSERT ON t TO app_reader;
            SET ROLE app_reader; GRANT SELECT ON t TO app_writer; RESET ROLE;
            """, Token);
        (await database.ScalarAsync<string>(OfReader, Token)).Should().Be("t t t");

        // Without the option, PostgreSQL refuses to take from a role what it gave to others: only the server knows it.
        await ConvergenceHarness.PublishAsync(Compile(version, "CREATE TABLE t (id int); GRANT INSERT ON t TO app_reader;"), database, IsStrict);

        (await database.ScalarAsync<string>(OfReader, Token)).Should().Be("f t f");
    }

    [Theory, PostgresVersionData]
    public async Task What_others_gave_can_be_taken(int version)
    {
        const string Table = "CREATE TABLE t (id int); GRANT SELECT, INSERT ON t TO app_reader WITH GRANT OPTION;";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync(Table + """
            SET ROLE app_reader; GRANT SELECT, INSERT ON t TO app_writer WITH GRANT OPTION; GRANT SELECT ON t TO PUBLIC;
            SET ROLE app_writer; GRANT SELECT ON t TO app_owner; RESET ROLE; GRANT INSERT ON t TO app_writer;
            """, Token);
        var project = Compile(version, Table + "REVOKE SELECT, INSERT ON t FROM app_writer; REVOKE SELECT ON t FROM PUBLIC, app_owner;");

        (await ConvergenceHarness.CompareAsync(project, database)).Differences.Should().NotBeEmpty();
        await ConvergenceHarness.PublishAsync(project, database);

        const string Acl = "SELECT relacl::text FROM pg_class WHERE relname = 't'";
        (await database.ScalarAsync<string>(Acl, Token)).Should().EndWith(",app_reader=a*r*/postgres}").And.NotContain("app_writer");
        (await ConvergenceHarness.CompareAsync(project, database)).Differences.Should().BeEmpty();

        // The option finds what the project does not say.
        await database.ExecuteAsync("SET ROLE app_reader; GRANT SELECT ON t TO app_writer; RESET ROLE", Token);
        (await ConvergenceHarness.PublishAsync(Compile(version, Table), database, IsStrict)).Should().Contain("REVOKE SELECT").And.NotContain("INSERT");
        (await database.ScalarAsync<string>(Acl, Token)).Should().NotContain("app_writer");
    }

    [Theory, PostgresVersionData]
    public async Task Only_the_default_privileges_of_its_owner_explain_a_privilege(int version)
    {
        const string Script = "ALTER DEFAULT PRIVILEGES FOR ROLE app_owner GRANT SELECT ON TABLES TO app_reader; CREATE TABLE t (id int); CREATE TABLE u (id int); ALTER TABLE u OWNER TO app_owner;";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync(Script + "GRANT SELECT ON t, u TO app_reader", Token);

        (await ConvergenceHarness.PublishAsync(Compile(version, Script), database, IsStrict)).Should().Contain("""REVOKE SELECT ON TABLE "public"."t" FROM "app_reader" """.TrimEnd()).And.NotContain("\"u\"");
    }

    [Theory, PostgresVersionData]
    public async Task What_is_created_again_gets_nothing_more(int version)
    {
        static string Script(string columns, string type) => $"""
            CREATE TABLE t (id int, b int); CREATE VIEW v AS SELECT {columns} FROM t; CREATE FUNCTION f() RETURNS {type} LANGUAGE sql AS 'SELECT 1::{type}';
            """;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync(Script("id, b", "int") + """
            GRANT SELECT ON v TO app_writer;
            ALTER DEFAULT PRIVILEGES FOR ROLE postgres GRANT ALL ON TABLES TO app_reader WITH GRANT OPTION;
            ALTER DEFAULT PRIVILEGES FOR ROLE postgres GRANT SELECT ON TABLES TO app_writer WITH GRANT OPTION;
            ALTER DEFAULT PRIVILEGES FOR ROLE postgres REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC;
            """, Token);

        await ConvergenceHarness.PublishAsync(Compile(version, Script("b, id", "bigint")), database);

        (await database.ScalarAsync<string>("SELECT aclexplode::text FROM (SELECT string_agg(grantee::regrole || ' ' || privilege_type || ' ' || is_grantable, ', ') AS aclexplode FROM pg_class, aclexplode(relacl) WHERE relname = 'v' AND grantee <> relowner) s", Token))
            .Should().Be("app_writer SELECT false");
        (await database.ScalarAsync<bool>("SELECT has_function_privilege('app_reader', 'f()', 'EXECUTE')", Token)).Should().BeTrue();
    }

    [Theory, PostgresVersionData]
    public async Task A_new_object_has_exactly_what_the_project_says(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("ALTER DEFAULT PRIVILEGES FOR ROLE postgres GRANT SELECT, INSERT ON TABLES TO app_reader WITH GRANT OPTION", Token);
        var project = Compile(version, "CREATE TABLE t (id int); GRANT SELECT ON t TO app_reader; ALTER TABLE t OWNER TO app_owner;");

        await ConvergenceHarness.PublishAsync(project, database, IsStrict);

        (await ConvergenceHarness.CompareAsync(project, database)).Differences.Should().BeEmpty();
        (await database.ScalarAsync<string>("SELECT relacl::text FROM pg_class WHERE relname = 't'", Token)).Should().Contain("app_reader=r/");
        (await ConvergenceHarness.PublishAsync(project, database, IsStrict)).Should().NotContainAny("GRANT", "REVOKE SELECT", "REVOKE INSERT");
    }

    [Theory, PostgresVersionData]
    public async Task A_deployment_that_stops_shows_no_other_rows(int version)
    {
        const string Rows = "SET ROLE app_reader; SELECT count(*) FROM t";
        static OptionSet InBatches(OptionSet options) => options.With(DeploymentOptions.TransactionMode, TransactionMode.PerBatch);
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await ConvergenceHarness.PublishAsync(
            Compile(version, "CREATE TABLE t (id int, x int); ALTER TABLE t ENABLE ROW LEVEL SECURITY; GRANT SELECT ON t TO app_reader; CREATE POLICY a ON t USING (true); CREATE POLICY r ON t AS RESTRICTIVE USING (x > 0);"), database, InBatches);
        await database.ExecuteAsync("INSERT INTO t VALUES (1, -1), (2, 5)", Token);

        // The constraint is wrong for the rows, and the restrictive policy must be created again.
        var next = Compile(version, "CREATE TABLE t (id int, x int, CONSTRAINT c CHECK (x > 100)); ALTER TABLE t ENABLE ROW LEVEL SECURITY; GRANT SELECT ON t TO app_reader; CREATE POLICY a ON t USING (true); CREATE POLICY r ON t AS RESTRICTIVE FOR SELECT USING (x > 0);");
        var publish = async () => await ConvergenceHarness.PublishAsync(next, database, InBatches);

        await publish.Should().ThrowAsync<Exception>();
        (await database.ScalarAsync<long>("SELECT count(*) FROM pg_policy", Token)).Should().Be(2);
        await using var connection = await database.OpenConnectionAsync(Token);
        await PostgresServer.ExecuteAsync(connection, Rows.Split(';')[0], Token);
        await using var command = new Npgsql.NpgsqlCommand(Rows.Split(';')[1], connection);
        (await command.ExecuteScalarAsync(Token)).Should().Be(1L);
    }

    [Theory, PostgresVersionData]
    public async Task Default_privileges_do_not_give_what_a_project_takes(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("ALTER DEFAULT PRIVILEGES FOR ROLE postgres GRANT SELECT, INSERT ON TABLES TO app_reader", Token);
        var project = Compile(version, "CREATE TABLE t (id int); REVOKE INSERT ON t FROM app_reader;");

        await ConvergenceHarness.PublishAsync(project, database);

        (await database.ScalarAsync<string>(OfReader, Token)).Should().Be("t f f");
        (await ConvergenceHarness.CompareAsync(project, database)).Differences.Should().BeEmpty();
    }

    [Theory, PostgresVersionData]
    public async Task Owners_and_privileges_can_be_left_out(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("CREATE TABLE t (id int)", Token);
        var project = Compile(version, "CREATE TABLE t (id int); ALTER TABLE t OWNER TO app_owner; GRANT SELECT ON t TO app_reader; ALTER DEFAULT PRIVILEGES FOR ROLE app_owner GRANT SELECT ON TABLES TO app_reader;");

        (await ConvergenceHarness.PublishAsync(project, database, options => options.With(PrivilegeFacet.IgnoreOwner, true).With(PrivilegeFacet.IgnorePrivileges, true))).Should().NotContainAny("GRANT", "OWNER");
        (await ConvergenceHarness.PublishAsync(project, database, options => options.With(PrivilegeFacet.IgnorePrivileges, true))).Should().Contain("OWNER TO").And.NotContain("GRANT");
        (await ConvergenceHarness.PublishAsync(project, database, options => options.With(PrivilegeFacet.IgnoreOwner, true))).Should().Contain("GRANT SELECT").And.NotContain("OWNER TO");
    }

    [Theory, PostgresVersionData]
    public async Task A_policy_shows_the_rows_of_a_role(int version)
    {
        static string Script(string condition, string type) => $"""
            CREATE TABLE t (id {type}, who text); ALTER TABLE t ENABLE ROW LEVEL SECURITY; GRANT SELECT ON t TO app_reader;
            CREATE FUNCTION allowed(id {type}) RETURNS boolean LANGUAGE sql STABLE AS 'SELECT id > 1';
            CREATE POLICY p ON t FOR SELECT TO app_reader USING ({condition});
            """;

        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await ConvergenceHarness.PublishAsync(Compile(version, Script("allowed(id)", "int")), database);
        await database.ExecuteAsync("INSERT INTO t SELECT i, 'app_reader' FROM generate_series(1, 5) i", Token);
        (await CountAsync()).Should().Be(4);

        // The type of the column cannot change while a policy uses it, and the function is another one.
        await ConvergenceHarness.PublishAsync(Compile(version, Script("allowed(id) AND id < 4", "bigint")), database);
        (await CountAsync()).Should().Be(2);

        // The rows stay hidden once the policy is gone.
        await ConvergenceHarness.PublishAsync(Compile(version, Script("true", "bigint").Split("CREATE POLICY")[0]), database);
        (await CountAsync()).Should().Be(0);

        async Task<long> CountAsync()
        {
            await using var connection = await database.OpenConnectionAsync(Token);
            await PostgresServer.ExecuteAsync(connection, "SET ROLE app_reader", Token);
            await using var command = new Npgsql.NpgsqlCommand("SELECT count(*) FROM t", connection);
            return (long)(await command.ExecuteScalarAsync(Token))!;
        }
    }

    [Theory, PostgresVersionData]
    public async Task A_role_that_the_server_does_not_have_stops_the_deployment(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        var project = ProjectCompilation.Create(ElementKinds.All, new ProjectOptions { PostgresVersion = version, Roles = ["not_there"] })
            .WithAddedFiles([KeyValuePair.Create("a.sql", SourceText.From("CREATE TABLE t (id int); GRANT SELECT ON t TO not_there;"))]).GetResult(Token);
        var problems = new DiagnosticBag();
        await using var target = DatabaseConnection.Create(database.ConnectionString, null, _ => null, problems);
        var snapshot = await DatabaseReader.ReadAsync(target!, ElementKinds.All, DatabaseReadOptions.All, problems, Token);
        await using var connection = await target!.OpenAsync(problems, Token);

        var deployment = await PreparedDeployment.CreateAsync(
            ElementKinds.All, ModelComparer.Compare(ElementKinds.All, project.Model, snapshot!.Model), new("1.0.0", new("project", version), new("db", version)), ProductAssemblies.Messages, connection, isPublish: true, Token);

        deployment.Diagnostics.Should().ContainSingle(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Which.Descriptor.Should().Be(RolesCheck.MissingRole);
    }

    private static OptionSet IsStrict(OptionSet options) => options.With(PrivilegeFacet.DropPrivilegesNotInSource, true);

    private static Model Compile(int version, string script) =>
        ConvergenceHarness.Compile(new ConvergenceCase("x", [KeyValuePair.Create("a.sql", SourceText.From(script))]), version).Model;
}
