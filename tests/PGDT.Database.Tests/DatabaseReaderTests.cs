using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using PGDT.Catalogs;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Core.Refactoring;
using PGDT.Elements;
using PGDT.Elements.Extensions;
using PGDT.Elements.Schemas;
using PGDT.Elements.Security;
using PGDT.TestKit.ToyKinds;
using PGDT.Text;

namespace PGDT.Database.Tests;

[IntegrationTest]
public class DatabaseReaderTests(PostgresFixture postgres)
{
    private static readonly string[] ReferencedNames = ["citext", "pg_trgm", "cube", "earthdistance"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory, PostgresVersionData]
    public async Task A_database_gives_the_model_of_the_scripts_that_made_it(int version)
    {
        const string Script = """
            CREATE SCHEMA app;
            COMMENT ON SCHEMA app IS 'é "quoted"';
            CREATE SCHEMA "Sales Team" AUTHORIZATION postgres;
            CREATE EXTENSION citext SCHEMA app;
            CREATE EXTENSION pg_trgm;
            COMMENT ON EXTENSION pg_trgm IS 'mine';
            CREATE EXTENSION earthdistance;
            CREATE EXTENSION cube;
            """;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync(Script.Replace("CREATE EXTENSION earthdistance;", "", StringComparison.Ordinal) + "CREATE EXTENSION earthdistance; CREATE TEMPORARY TABLE t (id int);", Token);

        var (snapshot, diagnostics) = await ReadAsync(database);

        diagnostics.Should().BeEmpty();
        snapshot!.PostgresVersion.Should().Be(version);
        snapshot.ServerVersion.Should().StartWith(version.ToString(CultureInfo.InvariantCulture));
        var expected = Compile(Script, version);

        // Every database has these two, whether a project says it or not.
        ElementId[] always = [SchemaKind.IdOf("public"), ExtensionKind.IdOf("plpgsql")];
        var model = snapshot.Model;
        model.Elements.Where(element => !always.Contains(element.Id)).Select(Describe).Should().Equal(expected.Elements.Select(Describe));
        model.Elements.Where(element => always.Contains(element.Id)).Should().HaveCount(2).And.OnlyContain(element => element.Comment != null && !element.Get(SchemaKind.HasOwnComment));
        model.Dependencies.Dependencies.Where(dependency => !always.Contains(dependency.DependsOn)).Should().Equal(expected.Dependencies.Dependencies.Select(dependency => dependency with { Location = null }));
        model.Elements.Single(element => element.Id.Equals(SchemaKind.IdOf("Sales Team"))).Get(OwnerFacet.Owner).Should().Be("postgres");
        model.Elements.Single(element => element.Id.Equals(ExtensionKind.IdOf("citext"))).Get(ExtensionKind.Version).Should().NotBeNullOrEmpty();

        static string Describe(Element element) => $"{element.Id} {(element.Id.Kind == ExtensionKind.KindId ? element.Get(ExtensionKind.Schema) : null)} {(element.Get(SchemaKind.HasOwnComment) ? element.Comment : null)}";
    }

    [Theory, PostgresVersionData]
    public async Task Children_and_dependencies_are_read(int version)
    {
        const string Script = """
            CREATE TABLE app.t ("Id" integer NOT NULL, dropped integer, name text DEFAULT 'a'::text);
            COMMENT ON TABLE app.t IS 'é';
            CREATE UNLOGGED TABLE app.u (x integer);
            """;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync($"CREATE SCHEMA app; {Script} ALTER TABLE app.t DROP COLUMN dropped", Token);

        var (snapshot, _) = await ReadAsync(database, kinds: ToyProject.Kinds);

        var source = ToyProject.Compile(Script.Replace("dropped integer, ", "", StringComparison.Ordinal));
        ToyProject.Compare(source, snapshot!.Model).Should().BeEmpty();
        snapshot.Model.Elements.Select(element => $"{element.Id.Name} {element.Comment} {element.Get(ToyTableKind.IsUnlogged)} {element.Children.Length}")
            .Should().Equal("app.t é False 2", "app.u  True 1");
    }

    [Theory, PostgresVersionData]
    public async Task What_a_table_needs_is_found_through_its_parts(int version)
    {
        // Row types, columns and defaults have dependencies of their own, and an extension has members.
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("""
            CREATE SCHEMA app; CREATE EXTENSION citext SCHEMA app;
            CREATE TABLE app.a (id integer, name app.citext);
            CREATE TABLE app.b (a app.a, list app.a[], n text DEFAULT app.citext('x'));
            """, Token);

        var (snapshot, diagnostics) = await ReadAsync(database);

        diagnostics.Should().BeEmpty();
        snapshot!.Model.Dependencies.Dependencies.Select(dependency => dependency.ToString()).Should().BeEquivalentTo(
            "extension:citext -> schema:app",
            "table:app.a -> schema:app",
            "table:app.b -> schema:app",
            "column:app.a.name -> extension:citext",
            "column:app.b.a -> table:app.a",
            "column:app.b.list -> table:app.a",
            "column:app.b.n -> extension:citext");
    }

    [Theory, PostgresVersionData]
    public async Task What_no_kind_reads_is_reported(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("""
            CREATE SCHEMA app; CREATE SCHEMA other; CREATE EXTENSION hstore SCHEMA app;
            CREATE TABLE app.hstore_member (id int); ALTER EXTENSION hstore ADD TABLE app.hstore_member;
            CREATE TABLE app.b (id serial PRIMARY KEY, EXCLUDE (id WITH =)); CREATE TABLE app.a (id int NOT NULL); CREATE INDEX i ON app.a (id);
            CREATE TYPE app.row AS (a int); CREATE UNLOGGED TABLE app.c OF app.row WITH (fillfactor = 50); ALTER TABLE app.c ENABLE ROW LEVEL SECURITY; CREATE INDEX ON app.hstore_member (id);
            CREATE AGGREGATE app.g (int) (sfunc = int4pl, stype = int); CREATE AGGREGATE other.f (int) (sfunc = int4pl, stype = int);
            """, Token);

        (await ReadAsync(database)).Diagnostics.Select(diagnostic => $"{diagnostic.Severity} {ProductAssemblies.Render(diagnostic.Message)}").Should().Equal(
            Unread("aggregate", 2, "app.g(integer)"),
            "Warning The result does not have everything about the table app.c, because PGDT does not support this yet: OF.");

        // Only about the schemas to read.
        (await ReadAsync(database, new(["other"], []))).Diagnostics.Should().ContainSingle();
        (await ReadAsync(database, new([], ["app", "other"]))).Diagnostics.Should().BeEmpty();

        static string Unread(string type, int count, string example) =>
            $"Warning The result does not have every object, because PGDT does not support this type yet: {type}. Objects found: {count}, such as {example}.";
    }

    [Theory, PostgresVersionData]
    public async Task Objects_without_a_schema_are_reported(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("""
            CREATE EXTENSION postgres_fdw;
            CREATE PUBLICATION changes; CREATE FOREIGN DATA WRAPPER fdw; CREATE SERVER other FOREIGN DATA WRAPPER fdw; CREATE USER MAPPING FOR public SERVER other;
            CREATE FUNCTION public.f() RETURNS event_trigger LANGUAGE plpgsql AS 'BEGIN END'; CREATE EVENT TRIGGER watch ON ddl_command_end EXECUTE FUNCTION public.f();
            CREATE TYPE public.shell; CREATE TYPE public.pair AS (a int); CREATE CAST (public.pair AS text) WITH INOUT; ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO public;
            CREATE SCHEMA other; CREATE TYPE other.span AS RANGE (subtype = int4); ALTER DEFAULT PRIVILEGES IN SCHEMA other GRANT SELECT ON TABLES TO public;
            """, Token);

        (await ReadAsync(database, new([], ["other"]))).Diagnostics.Select(diagnostic => $"{diagnostic.Message.Arguments[0].Value} {diagnostic.Message.Arguments[1].Value}").Should().Equal(
            "cast 1", "event trigger 1", "foreign-data wrapper 1", "publication 1", "server 1", "type 1", "user mapping 1");
        (await ReadAsync(database, new(["public"], []))).Diagnostics.Should().ContainSingle();
    }

    [Theory, PostgresVersionData]
    public async Task Objects_that_disappear_during_the_read_are_not_an_error(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var writer = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await database.ExecuteAsync("CREATE FUNCTION public.f() RETURNS int LANGUAGE sql AS 'SELECT 1'", Token);
                await database.ExecuteAsync("DROP FUNCTION public.f()", Token);
            }
        }, Token);

        for (var attempt = 0; attempt < 60; attempt++)
        {
            (await ReadAsync(database)).Snapshot.Should().NotBeNull();
        }

        await stop.CancelAsync();
        await writer;
    }

    [Theory, PostgresVersionData]
    public async Task The_default_comments_can_be_in_the_scripts(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("CREATE EXTENSION citext; CREATE EXTENSION pg_trgm; COMMENT ON EXTENSION pg_trgm IS 'mine'", Token);
        var target = (await ReadAsync(database)).Snapshot!.Model;

        Compare("CREATE SCHEMA public; COMMENT ON SCHEMA public IS 'standard public schema'; CREATE EXTENSION citext; COMMENT ON EXTENSION citext IS 'data type for case-insensitive character strings'; CREATE EXTENSION pg_trgm; COMMENT ON EXTENSION pg_trgm IS 'mine'")
            .Should().BeEmpty();
        Compare("CREATE EXTENSION citext; CREATE EXTENSION pg_trgm; COMMENT ON EXTENSION pg_trgm IS 'mine'").Should().BeEmpty();
        Compare("CREATE EXTENSION citext; COMMENT ON EXTENSION citext IS 'other'; CREATE EXTENSION pg_trgm").Should().Equal("extension:citext", "extension:pg_trgm");

        // Without its comment, the extension is not as a script with the default one wants it.
        await database.ExecuteAsync("COMMENT ON EXTENSION citext IS NULL", Token);
        target = (await ReadAsync(database)).Snapshot!.Model;
        Compare("CREATE EXTENSION citext; COMMENT ON EXTENSION citext IS 'data type for case-insensitive character strings'").Should().Equal("extension:citext");
        Compare("CREATE EXTENSION citext").Should().BeEmpty();

        IEnumerable<string> Compare(string script)
        {
            var source = Compile(script, version);
            var comparer = new ElementComparer(ElementKinds.All, new(source, TargetRenames.None(target)));
            return source.Elements.Select(element => comparer.Compare(element, target.Find(element.Id))).OfType<Difference>().Select(difference => difference.Id.ToString());
        }
    }

    [Theory, PostgresVersionData]
    public async Task Schemas_can_be_chosen(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("""CREATE SCHEMA a; CREATE SCHEMA b; CREATE SCHEMA "C"; CREATE EXTENSION hstore SCHEMA a;""", Token);

        (await SchemasAsync(new(["a", "C"], []))).Should().Equal("C", "a");
        (await SchemasAsync(new([], ["a", "public"]))).Should().Equal("C", "b");
        (await SchemasAsync(new(["a", "b"], ["b"]))).Should().Equal("a");

        var (snapshot, diagnostics) = await ReadAsync(database, new(["a", "c"], ["pg_catalog"]));
        snapshot.Should().BeNull();
        diagnostics.Select(diagnostic => diagnostic.Code + ProductAssemblies.Render(diagnostic.Message)).Should().Equal(
            "PGDT0013The database has no schema c. Correct the name: capitals count.",
            "PGDT0013The database has no schema pg_catalog. Correct the name: capitals count.");

        async Task<IEnumerable<string>> SchemasAsync(DatabaseReadOptions options)
        {
            var model = (await ReadAsync(database, options)).Snapshot!.Model;

            // An extension belongs to the database.
            model.Elements.Should().Contain(element => element.Id.Equals(ExtensionKind.IdOf("hstore")));
            return model.Elements.Where(element => element.Id.Kind == SchemaKind.KindId).Select(element => element.Id.Name.Name);
        }
    }

    [Theory, PostgresVersionData]
    public async Task A_model_is_what_the_database_was_at_one_moment(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("CREATE SCHEMA a; CREATE EXTENSION hstore SCHEMA a", Token);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);

        // The schema, its comment and the place of the extension always change together.
        var writer = Task.Run(async () =>
        {
            for (var isA = true; !stop.IsCancellationRequested; isA = !isA)
            {
                var (from, to) = isA ? ("a", "b") : ("b", "a");
                await database.ExecuteAsync($"BEGIN; CREATE SCHEMA {to}; COMMENT ON SCHEMA {to} IS 'x'; ALTER EXTENSION hstore SET SCHEMA {to}; DROP SCHEMA {from}; COMMIT", Token);
            }
        }, Token);

        HashSet<string> seen = [];
        for (var attempt = 0; attempt < 60; attempt++)
        {
            var (snapshot, diagnostics) = await ReadAsync(database, new([], ["public"]));
            diagnostics.Should().BeEmpty();
            var schema = snapshot!.Model.Elements.Single(element => element.Id.Kind == SchemaKind.KindId);
            snapshot.Model.Elements.Single(element => element.Id.Equals(ExtensionKind.IdOf("hstore"))).Get(ExtensionKind.Schema).Should().Be(schema.Id);
            snapshot.Model.Dependencies.Dependencies.Should().ContainSingle(dependency => dependency.DependsOn.Equals(schema.Id));
            seen.Add(schema.Id.Name.Name);
        }

        await stop.CancelAsync();
        await writer;
        seen.Should().HaveCount(2, "the test proves nothing when the database does not change");
    }

    [Theory, PostgresVersionData]
    public async Task A_large_database_is_read_with_the_same_number_of_queries(int version)
    {
        await using var small = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await using var large = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await large.ExecuteAsync("""
            DO $$ BEGIN
                FOR i IN 1..5000 LOOP
                    EXECUTE format('CREATE SCHEMA s%s', i); EXECUTE format('COMMENT ON SCHEMA s%s IS %L', i, i);
                    IF i % 500 = 0 THEN COMMIT; END IF;
                END LOOP;
            END $$;
            """, Token);

        var (few, _) = await MeasureAsync(small);
        var watch = Stopwatch.StartNew();
        var (many, count) = await MeasureAsync(large);

        count.Should().Be(5_002);
        many.Should().Be(few).And.BeLessThan(100, "a UNION counts for each of its parts");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));

        async Task<(int Commands, int Elements)> MeasureAsync(PostgresDatabase database)
        {
            // Npgsql describes each round trip in an activity, with the text of all its commands.
            var commands = 0;
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Npgsql",
                Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    var text = activity.GetTagItem("db.query.text") ?? activity.GetTagItem("db.statement");
                    if (text is string sql && activity.TagObjects.Any(tag => database.Name.Equals(tag.Value) || $"{tag.Value}".Contains(database.Name, StringComparison.Ordinal)))
                    {
                        Interlocked.Add(ref commands, sql.Split("SELECT").Length);
                    }
                },
            };
            ActivitySource.AddActivityListener(listener);
            var (snapshot, _) = await ReadAsync(database);
            commands.Should().BePositive();
            return (commands, snapshot!.Model.Elements.Length);
        }
    }

    [Theory, PostgresVersionData]
    public async Task Failures_are_explained_without_the_password(int version)
    {
        const string Password = "S3cret;x";
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        var role = $"{database.Name}_reader";
        await database.ExecuteAsync($"CREATE ROLE {role} LOGIN PASSWORD '{Password}'", Token);
        try
        {
            // The right to connect is enough.
            (await ReadAsync(database, change: $"Username={role};Password='{Password}'")).Diagnostics.Should().BeEmpty();

            var wrong = await ReadAsync(database, change: $"Username={role};Password=wr0ng");
            Text(wrong).Should().StartWith("PGDT0010: PGDT cannot connect to ").And.EndWith($"/{database.Name}: password authentication failed for user \"{role}\".");
            Text(await ReadAsync(database, change: "Database=nowhere")).Should().EndWith("/nowhere: database \"nowhere\" does not exist.");
            Text(await ReadAsync(database, change: "Host=127.0.0.1;Port=1")).Should().StartWith("PGDT0010: PGDT cannot connect to 127.0.0.1:1/");

            // Npgsql only sees some mistakes when it connects.
            Text(await ReadAsync(database, change: "Port=70000")).Should().StartWith("PGDT0009: ");
            Text(await ReadAsync(database, change: "Encoding=nope")).Should().StartWith("PGDT0009: ");

            // A server repeats a name in its errors. By mistake, it can be the password.
            Text(await ReadAsync(database, change: "Username=S3cret;Password=S3cret")).Should().EndWith("for user \"***\".");
        }
        finally
        {
            await database.ExecuteAsync($"DROP ROLE {role}", Token);
        }

        static string Text((DatabaseSnapshot? Snapshot, IReadOnlyList<Diagnostic> Diagnostics) result)
        {
            result.Snapshot.Should().BeNull();
            var diagnostic = result.Diagnostics.Should().ContainSingle().Which;
            return $"{diagnostic.Code}: {ProductAssemblies.Render(diagnostic.Message)}";
        }
    }

    [Theory, PostgresVersionData]
    public async Task A_query_cannot_wait_forever_nor_write(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("CREATE SEQUENCE numbers", Token);

        var (snapshot, diagnostics) = await ReadAsync(database, change: "Command Timeout=1", kinds: new([new SlowKind("SELECT 0::oid, 0::oid FROM pg_sleep(60)")]));
        snapshot.Should().BeNull();
        ProductAssemblies.Render(diagnostics.Should().ContainSingle().Which.Message).Should().EndWith(": canceling statement due to statement timeout.");

        (_, diagnostics) = await ReadAsync(database, kinds: new([new SlowKind("SELECT 0::oid, 0::oid, nextval('public.numbers')")]));
        ProductAssemblies.Render(diagnostics.Should().ContainSingle().Which.Message).Should().EndWith(": cannot execute nextval() in a read-only transaction.");

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancellation.CancelAfter(500);
        var read = () => ReadAsync(database, kinds: new([new SlowKind("SELECT 0::oid, 0::oid FROM pg_sleep(60)")]), token: cancellation.Token);
        await read.Should().ThrowAsync<OperationCanceledException>();
    }

    private static async Task<(DatabaseSnapshot? Snapshot, IReadOnlyList<Diagnostic> Diagnostics)> ReadAsync(
        PostgresDatabase database, DatabaseReadOptions? options = null, string change = "", ElementKindRegistry? kinds = null, CancellationToken? token = null)
    {
        var diagnostics = new DiagnosticBag();
        await using var connection = DatabaseConnection.Create($"{database.ConnectionString};{change}", null, _ => null, diagnostics);
        var snapshot = await DatabaseReader.ReadAsync(connection!, kinds ?? ElementKinds.All, options ?? DatabaseReadOptions.All, diagnostics, token ?? Token);
        return (snapshot, diagnostics.ToImmutable());
    }

    private static Model Compile(string script, int version)
    {
        var options = new ProjectOptions { PostgresVersion = version, Roles = ["postgres"] };
        var result = ProjectCompilation.Create(ElementKinds.All, options, ReferencedNames.Select(name => ReferencedExtension.BuiltIn(version, name)!))
            .WithAddedFiles([KeyValuePair.Create("a.sql", SourceText.From(script))]).GetResult(Token);
        result.Diagnostics.Should().BeEmpty();
        return result.Model;
    }

    private sealed class SlowKind(string sql) : IElementKind, ICatalogReader
    {
        public string Id => "slow";

        public Message DisplayName => new SchemaKind().DisplayName;

        public ImmutableArray<ElementProperty> Properties => [];

        public string DocumentationPage => "concepts.md";

        public ImmutableArray<CatalogQuery> Queries => [new(sql, (_, _) => { })];
    }
}
