using System.Text.Json;
using PGDT.Core.Modeling;
using PGDT.Package;

namespace PGDT.Cli.Tests;

/// <summary>An application shell and its plugins, in one database (ADR 0011).</summary>
public sealed class SharedDatabaseTests(PostgresFixture postgres) : IDisposable
{
    /// <summary>Every kind that a shell can offer. Later kinds are added here.</summary>
    private const string Shell = """
        CREATE SCHEMA shell;
        CREATE EXTENSION citext SCHEMA shell;
        CREATE SEQUENCE shell.numbers;
        CREATE TYPE shell.state AS ENUM ('on', 'off');
        CREATE COLLATION shell.sorted (LOCALE = 'C');
        CREATE TYPE shell.place AS (street text, town text);
        CREATE DOMAIN shell.positive AS integer CHECK (VALUE > 0);
        CREATE TYPE shell.span AS RANGE (SUBTYPE = numeric);
        CREATE TABLE shell.users (id integer PRIMARY KEY, name shell.citext NOT NULL, state shell.state NOT NULL DEFAULT 'on', code text UNIQUE);
        CREATE INDEX users_by_state ON shell.users (state);
        COMMENT ON TABLE shell.users IS 'All users';
        CREATE TABLE shell.events (id integer, source text NOT NULL, PRIMARY KEY (id, source)) PARTITION BY LIST (source);
        CREATE INDEX events_source ON shell.events (source);
        CREATE TABLE shell.events_shell PARTITION OF shell.events FOR VALUES IN ('shell') WITH (fillfactor = 90);
        CREATE FUNCTION shell.label_of(person integer) RETURNS text LANGUAGE sql STABLE AS 'SELECT name FROM shell.users WHERE id = person';
        CREATE FUNCTION shell.next_day(day date, days integer DEFAULT 1) RETURNS date LANGUAGE sql IMMUTABLE RETURN day + days;
        CREATE PROCEDURE shell.clean() LANGUAGE sql AS 'DELETE FROM shell.events';
        CREATE AGGREGATE shell.longest(text) (SFUNC = text_larger, STYPE = text);
        CREATE STATISTICS shell.users_state ON state, code FROM shell.users;
        CREATE FUNCTION shell.watch() RETURNS event_trigger LANGUAGE plpgsql AS 'BEGIN END';
        CREATE EVENT TRIGGER watch ON ddl_command_end EXECUTE FUNCTION shell.watch();
        CREATE VIEW shell.active AS SELECT id, name FROM shell.users WHERE state = 'on';
        CREATE MATERIALIZED VIEW shell.totals AS SELECT state, count(*) AS count FROM shell.users GROUP BY state;
        ALTER TABLE shell.events_shell OWNER TO app_owner;
        GRANT USAGE ON SCHEMA shell TO app_reader; GRANT SELECT ON shell.users TO app_reader; GRANT SELECT (id) ON shell.active TO app_writer; REVOKE EXECUTE ON FUNCTION shell.label_of(integer) FROM PUBLIC;
        ALTER DEFAULT PRIVILEGES FOR ROLE app_owner IN SCHEMA shell GRANT SELECT ON TABLES TO app_reader; ALTER DEFAULT PRIVILEGES FOR ROLE app_owner REVOKE USAGE ON TYPES FROM PUBLIC;
        ALTER TABLE shell.users ENABLE ROW LEVEL SECURITY; CREATE POLICY own ON shell.users USING (code = current_user);
        """;

    private const string Billing = """
        CREATE SCHEMA billing;
        CREATE TABLE billing.invoices (
            id integer PRIMARY KEY DEFAULT nextval('shell.numbers'),
            owner integer NOT NULL REFERENCES shell.users,
            code text REFERENCES shell.users (code),
            state shell.state DEFAULT 'off',
            address shell.place,
            quantity shell.positive,
            period shell.span,
            label shell.citext,
            reference text COLLATE shell.sorted);
        CREATE TABLE billing.events PARTITION OF shell.events (CHECK (id > 0)) FOR VALUES IN ('billing');
        CREATE TABLE billing.notes (event integer, source text, FOREIGN KEY (event, source) REFERENCES shell.events);
        CREATE FUNCTION billing.owner_of(invoice integer) RETURNS text LANGUAGE sql STABLE AS 'SELECT shell.label_of(owner) FROM billing.invoices WHERE id = invoice';
        CREATE FUNCTION billing.is_late(due date) RETURNS boolean LANGUAGE sql STABLE RETURN shell.next_day(due) < current_date;
        CREATE PROCEDURE billing.close(state shell.state) LANGUAGE sql BEGIN ATOMIC UPDATE billing.invoices SET state = close.state WHERE shell.label_of(owner) IS NULL; END;
        CREATE FUNCTION billing.check_owner() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            person shell.users%ROWTYPE;
        BEGIN
            SELECT * INTO person FROM shell.users WHERE id = new.owner;
            IF person.state <> 'on' THEN
                RAISE EXCEPTION '% cannot have an invoice', shell.label_of(person.id);
            END IF;
            RETURN new;
        END;
        $$;
        CREATE TRIGGER check_owner BEFORE INSERT ON billing.invoices FOR EACH ROW EXECUTE FUNCTION billing.check_owner();
        CREATE AGGREGATE billing.last_state(shell.state) (SFUNC = enum_larger, STYPE = shell.state);
        CREATE EVENT TRIGGER watch_billing ON sql_drop EXECUTE FUNCTION shell.watch();
        CREATE VIEW billing.states AS SELECT billing.last_state(state) AS state, shell.longest(code) AS code FROM billing.invoices;
        CREATE VIEW billing.users AS SELECT * FROM shell.users;
        GRANT USAGE ON SCHEMA billing TO app_reader; ALTER TABLE billing.invoices OWNER TO app_owner; GRANT SELECT ON billing.invoices TO app_reader;
        ALTER TABLE billing.invoices ENABLE ROW LEVEL SECURITY; CREATE POLICY mine ON billing.invoices USING (owner IN (SELECT id FROM shell.users) AND shell.label_of(owner) = current_user);
        CREATE VIEW billing.owners AS SELECT i.id, a.name, t.count FROM billing.invoices i JOIN shell.active a ON i.owner = a.id LEFT JOIN shell.totals t ON t.state = i.state;
        """;

    private const string Planning = """
        CREATE SCHEMA planning;
        CREATE TABLE planning.tasks (id integer PRIMARY KEY, owner integer REFERENCES shell.users);
        """;

    // Generated names are not the subject.
    private static readonly string[] Hidden = ["PGDT1033"];

    private readonly Dictionary<string, string> _nuGetIds = [];
    private readonly string _directory = Directory.CreateTempSubdirectory("pgdt shared ").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task Plugins_live_next_to_their_shell(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        Offer("Shell", Shell, version: "2.1.0");
        Build("Billing", Billing, "Shell");
        Build("Planning", Planning, "Shell");

        // The shell has to be there first.
        var (code, output, error) = Run("publish", "--source=Billing.pgpac", "--target", database.ConnectionString);
        (code, output).Should().Be((ExitCode.ToolFailure, ""));
        error.Should().Contain("error PGDT4016: The target does not have what this project uses of the package Shell 2.1.0: ")
            .And.Contain("shell.users").And.Contain("shell.positive").And.Contain("shell.label_of(integer)").And.NotContain("shell.users.id", "the table says enough").And.NotContain("users_by_state");
        (await SchemasAsync()).Should().Be("public", "nothing was changed");

        foreach (var name in new[] { "Shell", "Billing", "Planning" })
        {
            Publish(name).Should().NotBeEmpty();
            await database.ExecuteAsync(name switch
            {
                "Shell" => "INSERT INTO shell.users (id, name, code) VALUES (1, 'Ann', 'a')",
                "Billing" => "INSERT INTO billing.invoices (owner, code, address, period) VALUES (1, 'a', '(x,y)', '[1,2)')",
                _ => "INSERT INTO planning.tasks VALUES (1, 1)",
            }, Token);
        }

        // No publish has something to say about the others.
        foreach (var name in new[] { "Shell", "Billing", "Planning" })
        {
            Publish(name).Should().Contain("There is nothing to do.");
            Run("compare", $"--source={name}.pgpac", "--target", database.ConnectionString, "--include-schemas", name.ToLowerInvariant(), "--fail-on-diff").Code.Should().Be(ExitCode.Success);
        }

        // A plugin can drop what it does not have any more, when it says what it owns.
        await database.ExecuteAsync("CREATE EXTENSION hstore; CREATE TABLE billing.old (id int)", Token);
        (code, _, error) = Run("publish", "--source=Billing.pgpac", "--target", database.ConnectionString, "--drop-objects-not-in-source");
        code.Should().Be(ExitCode.ToolFailure);
        error.Should().Contain("error PGDT4018: This project shares its database with others, because it references Shell.").And.Contain("includeSchemas with the schemas of this project: billing.");
        (await TablesAsync()).Should().Be("billing.events,billing.invoices,billing.notes,billing.old,planning.tasks,shell.events_shell,shell.users");
        Publish("Billing", "--drop-objects-not-in-source", "--include-schemas=billing").Should().Contain("Drop the table billing.old").And.NotContain("hstore");
        (await TablesAsync()).Should().Be("billing.events,billing.invoices,billing.notes,planning.tasks,shell.events_shell,shell.users");
        (await database.ScalarAsync<long>("SELECT count(*) FROM pg_extension WHERE extname IN ('hstore', 'citext')", Token)).Should().Be(2);

        // And an empty project removes it, once someone accepts to lose its data.
        Build("Nothing", "");
        string[] remove = ["--drop-objects-not-in-source", "--include-schemas=billing"];
        Run(["publish", "--source=Nothing.pgpac", "--target", database.ConnectionString, .. remove]).Code.Should().Be(ExitCode.DataLossBlocked);
        Publish("Nothing", [.. remove, "--block-on-possible-data-loss=false"]);
        (await SchemasAsync()).Should().Be("planning,public,shell");
        (await database.ScalarAsync<long>("SELECT count(*) FROM planning.tasks JOIN shell.users ON owner = users.id", Token)).Should().Be(1);

        Task<string?> SchemasAsync() => database.ScalarAsync<string>("SELECT string_agg(nspname, ',' ORDER BY nspname) FROM pg_namespace WHERE nspname !~ '^pg_' AND nspname <> 'information_schema'", Token);

        Task<string?> TablesAsync() => database.ScalarAsync<string>("SELECT string_agg(oid::regclass::text, ',' ORDER BY oid::regclass::text COLLATE \"C\") FROM pg_class WHERE relkind = 'r' AND oid >= 16384", Token);

        string Publish(string name, params string[] options)
        {
            var (result, text, problems) = Run(["publish", $"--source={name}.pgpac", "--target", database.ConnectionString, .. options]);
            result.Should().Be(ExitCode.Success, problems);
            problems.Should().NotContain("error").And.NotContain("PGDT4016").And.NotContain("PGDT4017");
            return text;
        }
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task Every_order_gives_the_same_database(int version)
    {
        const string shell = """
            CREATE SCHEMA shell;
            CREATE TABLE shell.users (id integer PRIMARY KEY, name text NOT NULL, note text);
            CREATE FUNCTION shell.name_of(person integer) RETURNS text LANGUAGE sql STABLE AS 'SELECT name FROM shell.users WHERE id = person';
            """;
        string[] names = ["Billing", "Planning", "Stock"];
        var states = new HashSet<string>();
        foreach (var order in Orders(names))
        {
            await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
            BuildAll(0, 0, 0, 0);
            Deploy(["Shell", .. order]);
            await database.ExecuteAsync("INSERT INTO shell.users VALUES (1, 'Ann', 'kept')", Token);
            foreach (var name in names)
            {
                await database.ExecuteAsync($"INSERT INTO {name}.items (owner, value) VALUES (1, 12)", Token);
            }

            // Each package gets a new version, alone, and all of them are deployed again.
            BuildAll(1, 0, 0, 0);
            Deploy(["Shell", .. order.Reverse()]);
            BuildAll(1, 1, 0, 0);
            Deploy([order[1], "Shell", order[2], order[0]]);
            BuildAll(1, 1, 1, 0);
            Deploy([.. order, "Shell"]);
            BuildAll(1, 1, 1, 1);
            Deploy([order[2], order[0], "Shell", order[1]]);

            // A plugin goes away. The others and the shell stay as they are.
            Build("Nothing", "");
            var (code, _, error) = Run("publish", "--source=Nothing.pgpac", "--target", database.ConnectionString, "--drop-objects-not-in-source", "--include-schemas=planning", "--block-on-possible-data-loss=false");
            code.Should().Be(ExitCode.Success, error);
            IsDeployed(["Shell", "Billing", "Stock"]);
            (await database.ScalarAsync<string>("SELECT concat_ws(',', u.name, u.note, b.value, s.value, to_regnamespace('planning')) FROM shell.users u JOIN billing.items b ON b.owner = u.id JOIN stock.items s ON s.owner = u.id", Token)).Should().Be("Ann,kept,12,12");
            Run("extract", "--connection", database.ConnectionString, "--output-file=state.pgpac").Code.Should().Be(ExitCode.Success);
            await using var state = File.OpenRead(Path.Combine(_directory, "state.pgpac"));
            using var package = PackageReader.Open(state);
            states.Add(System.Text.Encoding.UTF8.GetString(ModelJson.Serialize(package.ReadModel())));

            void Deploy(string[] all)
            {
                foreach (var name in all)
                {
                    var (result, _, problems) = Run("publish", $"--source={name}.pgpac", "--target", database.ConnectionString);
                    (result, problems).Should().Be((ExitCode.Success, ""), "{0} must follow {1}", name, string.Join(", ", all));
                }

                IsDeployed(all);
            }

            void IsDeployed(string[] all)
            {
                foreach (var name in all)
                {
                    Run("compare", $"--source={name}.pgpac", "--target", database.ConnectionString, "--include-schemas", name.ToLowerInvariant(), "--fail-on-diff").Should().Match<(ExitCode Code, string Output, string Error)>(run => run.Code == ExitCode.Success);
                }
            }
        }

        states.Should().ContainSingle("the order does not matter");

        void BuildAll(params int[] versions)
        {
            Offer("Shell", versions[0] == 0 ? shell : shell.Replace("note text", "note text DEFAULT '-', email text", StringComparison.Ordinal) + "CREATE INDEX users_email ON shell.users (email); CREATE VIEW shell.people AS SELECT id, name FROM shell.users;", version: $"{versions[0] + 1}.0.0");
            foreach (var (name, change) in names.Zip(versions[1..]))
            {
                var schema = name.ToLowerInvariant();
                var (column, view) = change == 0 ? ("value integer NOT NULL", "value") : ("value bigint NOT NULL, added date DEFAULT current_date", "value, added");
                Build(name, $"""
                    CREATE SCHEMA {schema};
                    CREATE TABLE {schema}.items (id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY, owner integer NOT NULL REFERENCES shell.users, {column});
                    CREATE VIEW {schema}.named AS SELECT id, shell.name_of(owner) AS name, {view} FROM {schema}.items;
                    """, "Shell");
            }
        }

        static IEnumerable<string[]> Orders(string[] names) =>
            names.Length < 2 ? [names] : names.SelectMany(first => Orders([.. names.Where(name => name != first)]).Select(rest => (string[])[first, .. rest]));
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task What_a_plugin_uses_can_be_missing_or_different(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        Offer("Shell", "CREATE SCHEMA shell; CREATE TABLE shell.users (id bigint PRIMARY KEY, code text UNIQUE, name text); COMMENT ON COLUMN shell.users.id IS 'new'", version: "3.0.0", nuGetId: "Contoso.Shell.Db");
        Build("Plugin", "CREATE SCHEMA plugin; CREATE TABLE plugin.t (id bigint REFERENCES shell.users, code text REFERENCES shell.users (code));", "Shell");

        // An older shell. What the plugin does not use does not count, nor do comments.
        await database.ExecuteAsync("CREATE SCHEMA shell; CREATE TABLE shell.users (id integer PRIMARY KEY)", Token);
        var (code, output, error) = Run("report", "--source=Plugin.pgpac", "--target", database.ConnectionString, "--output=json");
        code.Should().Be(ExitCode.Success, error);
        error.Should().Contain("error PGDT4016: The target does not have what this project uses of the package Shell 3.0.0 (NuGet package Contoso.Shell.Db): shell.users.code, ")
            .And.Contain("warning PGDT4017: The target has another version of shell.users.id, which this project uses and which belongs to the package Shell 3.0.0 (NuGet package Contoso.Shell.Db). type: integer → bigint")
            .And.NotContain("shell.users.name").And.NotContain("'new'");
        var report = JsonElement.Parse(output);
        report.GetProperty("checks")[0].GetProperty("passed").GetBoolean().Should().BeFalse();
        report.GetProperty("source").GetProperty("references").ToString().Should().Contain("Contoso.Shell.Db").And.Contain("3.0.0");

        // An option that leaves out the shell does not hide the problem.
        Run("publish", "--source=Plugin.pgpac", "--target", database.ConnectionString, "--include-schemas=plugin").Error.Should().Contain("PGDT4016").And.Contain("PGDT4017");
        (await database.ScalarAsync<long>("SELECT count(*) FROM pg_namespace WHERE nspname = 'plugin'", Token)).Should().Be(0);

        await database.ExecuteAsync("ALTER TABLE shell.users ADD code text UNIQUE, ALTER id TYPE bigint", Token);
        (code, _, error) = Run("publish", "--source=Plugin.pgpac", "--target", database.ConnectionString);
        (code, error).Should().Be((ExitCode.Success, ""));
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task What_a_type_is_made_of_counts(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        Build("Shell", """
            CREATE SCHEMA shell;
            CREATE TYPE shell.state AS ENUM ('on', 'off');
            CREATE TYPE shell.place AS (street text, town text, state shell.state);
            CREATE DOMAIN shell.home AS shell.place;
            CREATE DOMAIN shell.positive AS integer CONSTRAINT positive CHECK (VALUE > 0);
            CREATE TABLE shell.users (id integer PRIMARY KEY, name text);
            """);
        Build("Plugin", "CREATE SCHEMA plugin; CREATE TABLE plugin.t (home shell.home, quantity shell.positive, owner integer REFERENCES shell.users);", "Shell");
        Run("publish", "--source=Shell.pgpac", "--target", database.ConnectionString).Error.Should().BeEmpty();
        await database.ExecuteAsync("""
            ALTER TYPE shell.place DROP ATTRIBUTE town;
            ALTER TYPE shell.place ADD ATTRIBUTE city text;
            ALTER TYPE shell.state ADD VALUE 'other';
            ALTER DOMAIN shell.positive DROP CONSTRAINT positive;
            ALTER TABLE shell.users DROP COLUMN name;
            """, Token);

        var (code, _, error) = Run("publish", "--source=Plugin.pgpac", "--target", database.ConnectionString);

        code.Should().Be(ExitCode.Success, error);
        error.Should().Contain("warning PGDT4017: The target has another version of shell.place, ")
            .And.Contain("The target does not have shell.place.town.").And.Contain("Only the target has shell.place.city.")
            .And.Contain("another version of shell.state, ").And.Contain("The target does not have shell.positive.positive.")
            .And.NotContain("shell.users");
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task An_extension_does_not_go_from_one_project_to_another(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        Build("One", "CREATE SCHEMA one; CREATE EXTENSION citext SCHEMA one; CREATE TABLE one.t (a one.citext);");
        Build("Two", "CREATE SCHEMA two; CREATE EXTENSION citext SCHEMA two;");
        Build("Moved", "CREATE SCHEMA one; CREATE SCHEMA two; CREATE EXTENSION citext SCHEMA two; CREATE TABLE one.t (a two.citext);");
        Run("publish", "--source=One.pgpac", "--target", database.ConnectionString).Error.Should().BeEmpty();

        string[][] attempts = [[], ["--include-schemas=two"], ["--include-schemas=two", "--drop-objects-not-in-source"]];
        foreach (var options in attempts)
        {
            var (code, _, error) = Run(["publish", "--source=Two.pgpac", "--target", database.ConnectionString, .. options]);
            code.Should().Be(ExitCode.ToolFailure);
            error.Should().Contain("error PGDT4019: This step concerns every project of the database: Move the extension citext to the schema two.").And.Contain("one, one.t");
        }

        (await SchemaAsync()).Should().Be("one");

        // Nothing else is in the database.
        Run("publish", "--source=Moved.pgpac", "--target", database.ConnectionString).Code.Should().Be(ExitCode.Success);
        (await SchemaAsync()).Should().Be("two");

        // What the same deployment drops belongs to it.
        Build("Back", "CREATE SCHEMA one; CREATE SCHEMA two; CREATE EXTENSION citext SCHEMA one;");
        Run("publish", "--source=Back.pgpac", "--target", database.ConnectionString, "--include-schemas=one,two", "--drop-objects-not-in-source", "--block-on-possible-data-loss=false").Code.Should().Be(ExitCode.Success);
        (await SchemaAsync()).Should().Be("one");
        Run("publish", "--source=Moved.pgpac", "--target", database.ConnectionString).Code.Should().Be(ExitCode.Success);

        // Two projects can agree.
        Run("publish", "--source=Two.pgpac", "--target", database.ConnectionString).Code.Should().Be(ExitCode.Success);

        Task<string?> SchemaAsync() => database.ScalarAsync<string>("SELECT extnamespace::regnamespace::text FROM pg_extension WHERE extname = 'citext'", Token);
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task A_composition_deploys_everything(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        Build("Shell", Shell);
        Build("Billing", Billing, "Shell");
        Build("Planning", Planning, "Shell");
        Build("All", "", "Shell+", "Billing+", "Planning+");
        Run("publish", "--source=All.pgpac", "--target", database.ConnectionString).Error.Should().BeEmpty();
        Run("compare", "--source=All.pgpac", "--target", database.ConnectionString, "--fail-on-diff").Code.Should().Be(ExitCode.Success);
        await database.ExecuteAsync("INSERT INTO shell.users (id, name) VALUES (1, 'Ann')", Token);

        // The project that deploys a table renames it, whoever recorded the new name.
        File.WriteAllText(Path.Combine(_directory, "Shell.refactorlog.json"), """
            { "formatVersion": 1, "operations": [ { "id": "0197a2f4-0000-7000-8000-000000000001", "time": "2026-01-01T00:00:00Z", "operation": "rename", "kind": "table", "from": "shell.users", "to": "shell.people" } ] }
            """);
        Build("Shell", Shell.Replace("shell.users", "shell.people", StringComparison.Ordinal));
        Build("Billing", Billing.Replace("shell.users", "shell.people", StringComparison.Ordinal), "Shell");
        Build("Planning", Planning.Replace("shell.users", "shell.people", StringComparison.Ordinal), "Shell");
        Build("All", "", "Shell+", "Billing+", "Planning+");

        var (code, output, error) = Run("publish", "--source=All.pgpac", "--target", database.ConnectionString);

        code.Should().Be(ExitCode.Success, error);
        output.Should().Contain("Rename the table shell.users to shell.people");
        (await database.ScalarAsync<string>("SELECT name::text FROM shell.people", Token)).Should().Be("Ann");
    }

    [Fact, UnitTest]
    public void A_new_version_of_the_shell_can_break_a_plugin()
    {
        const string Plugin = "CREATE SCHEMA plugin;\nCREATE TABLE plugin.t (code text REFERENCES shell.users (code));";
        Build("Shell", "CREATE SCHEMA shell; CREATE TABLE shell.users (id int PRIMARY KEY, code text UNIQUE);");
        Build("Plugin", Plugin, "Shell");

        Offer("Shell", "CREATE SCHEMA shell; CREATE TABLE shell.users (id int PRIMARY KEY, code text UNIQUE, more text);", version: "2.0.0");
        Build("Plugin", Plugin, "Shell");

        Offer("Shell", "CREATE SCHEMA shell; CREATE TABLE shell.users (id int PRIMARY KEY, more text);", version: "3.0.0");
        TryBuild("Plugin", Plugin, "Shell").Should().Contain("Plugin.sql(2,").And.Contain("error PGDT2");
    }

    [Theory, UnitTest]
    [InlineData("CREATE TABLE shell.mine (id int);", "error PGDT3019: shell.mine cannot be in the schema shell, which belongs to the package Shell.")]
    [InlineData("CREATE SEQUENCE shell.mine;", "error PGDT3019: ")]
    [InlineData("CREATE TYPE shell.mine AS ENUM ('a');", "error PGDT3019: ")]
    [InlineData("ALTER DEFAULT PRIVILEGES FOR ROLE app_owner IN SCHEMA shell GRANT SELECT ON TABLES TO app_reader;", "error PGDT3019: ")]
    [InlineData("ALTER DEFAULT PRIVILEGES FOR ROLE app_owner GRANT SELECT ON TABLES TO app_reader;", null)]
    [InlineData("GRANT SELECT ON shell.users TO app_reader;", "error PGDT3010: ")]
    [InlineData("ALTER TABLE shell.users OWNER TO app_owner;", "error PGDT3010: ")]
    [InlineData("ALTER TABLE shell.users ENABLE ROW LEVEL SECURITY; CREATE POLICY mine ON shell.users USING (id > 0);", "error PGDT3010: ")]
    [InlineData("CREATE SCHEMA mine; CREATE TABLE mine.t (id int); CREATE INDEX i ON mine.t (id);", null)]
    [InlineData("CREATE TABLE public.mine (id serial);", null)]
    public void A_schema_has_one_owner(string script, string? expected)
    {
        Build("Shell", "CREATE SCHEMA shell; CREATE TABLE shell.users (id int); CREATE TABLE public.t (id int);");

        var problems = TryBuild("Plugin", script, "Shell");

        if (expected is null)
        {
            problems.Should().BeEmpty();
        }
        else
        {
            problems.Should().Contain(expected).And.Contain("1,");
        }

        // Who deploys the schema can add to it.
        TryBuild("Plugin", script, "Shell+").Should().BeEmpty();
    }

    [Fact, UnitTest]
    public void The_references_say_where_everything_comes_from()
    {
        Offer("Shell", "CREATE SCHEMA shell; CREATE TABLE shell.users (id int PRIMARY KEY);", version: "2.1.0", nuGetId: "Contoso.Shell.Db");
        Build("Billing", "CREATE SCHEMA billing; CREATE TABLE billing.t (id int PRIMARY KEY REFERENCES shell.users);", "Shell");
        Build("More", "CREATE SCHEMA more; CREATE TABLE more.t (id int REFERENCES billing.t);", "Billing");

        References("Billing").Should().Equal(new PackageReference(PackageReferenceKind.Package, "Shell", "2.1.0", NuGetId: "Contoso.Shell.Db"));
        References("More").Should().Equal(
            new PackageReference(PackageReferenceKind.Package, "Billing", "1.0.0"),
            new PackageReference(PackageReferenceKind.Package, "Shell", "2.1.0", NuGetId: "Contoso.Shell.Db", RequiredBy: "Billing"));

        // It is only a piece of information.
        TryBuild("Wrong", "CREATE SCHEMA wrong; CREATE TABLE wrong.t (id int REFERENCES shell.users);", "Billing").Should().Contain("error PGDT2");

        PackageReference[] References(string name)
        {
            using var package = PackageReader.Open(new MemoryStream(File.ReadAllBytes(Path.Combine(_directory, $"{name}.pgpac"))));
            return [.. package.ReadReferences().Where(reference => reference.Kind == PackageReferenceKind.Package)];
        }
    }

    private void Build(string name, string script, params string[] references) => TryBuild(name, script, references).Should().BeEmpty();

    private void Offer(string name, string script, string version, string? nuGetId = null)
    {
        if (nuGetId is not null)
        {
            _nuGetIds[name] = nuGetId;
        }

        Compile(name, script, version, []).Should().BeEmpty();
    }

    private string TryBuild(string name, string script, params string[] references) => Compile(name, script, "1.0.0", references);

    /// <param name="name">Of the project and of its Package.</param>
    /// <param name="script">Its only script.</param>
    /// <param name="version">Of the Package.</param>
    /// <param name="references">The names of other Packages, with a <c>+</c> for those to merge.</param>
    /// <returns>The errors and the warnings.</returns>
    private string Compile(string name, string script, string version, string[] references)
    {
        File.WriteAllText(Path.Combine(_directory, $"{name}.sql"), script);
        var items = new List<object> { new { kind = "build", path = $"{name}.sql" } };
        if (File.Exists(Path.Combine(_directory, $"{name}.refactorlog.json")))
        {
            items.Add(new { kind = "refactorlog", path = $"{name}.refactorlog.json" });
        }

        File.WriteAllText(Path.Combine(_directory, $"{name}.build.json"), JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            name,
            version,
            output = $"{name}.pgpac",
            properties = new { postgresVersion = 15, noWarn = Hidden },
            items,
            references = references.Select(reference => reference.TrimEnd('+')).Zip(references, (reference, written) => new Dictionary<string, string?>
            {
                ["kind"] = "package",
                ["path"] = $"{reference}.pgpac",
                ["mode"] = written.EndsWith('+') ? "merge" : "external",
                ["nuGetId"] = _nuGetIds.GetValueOrDefault(reference),
            }).Append(new() { ["kind"] = "extension", ["name"] = "citext" }).Concat(PostgresFixture.Roles.Select(role => new Dictionary<string, string?> { ["kind"] = "role", ["name"] = role })),
        }));
        return Run("compile", "--manifest", $"{name}.build.json").Error;
    }

    private (ExitCode Code, string Output, string Error) Run(params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = new CommandLineTool(output, error, new StringReader(""), _directory, _ => null).Run(arguments, Token);
        return (code, output.ToString(), error.ToString());
    }
}
