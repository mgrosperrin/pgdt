using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using PGDT.VisualStudio.Database;

namespace PGDT.VisualStudio.Tests;

/// <summary>What the windows of the extension do, with the real pgdt and without the windows.</summary>
public sealed partial class DatabaseTests(PostgresFixture postgres) : IDisposable
{
    private const string Secret = "not on any dïsk";
    private readonly Workbench _workbench = new();
    private readonly Texts _settings = new();
    private readonly Texts _safe = new();

    public void Dispose() => Directory.Delete(_workbench.Folder, true);

    [Theory, UnitTest]
    [InlineData(@"a", "a")]
    [InlineData(@"", "\"\"")]
    [InlineData(@"C:\a b\", @"""C:\a b\\""")]
    [InlineData(@"C:\a\", @"C:\a\")]
    [InlineData("say \"hi\"", @"""say \""hi\""""")]
    [InlineData(@"\""", @"""\\\""""")]
    public void A_program_reads_an_argument_as_it_was(string argument, string written) => Pgdt.CommandLine([argument]).Should().Be(written);

    [Fact, UnitTest]
    public void A_password_is_only_in_the_safe_and_only_for_its_server()
    {
        var connections = new Connections(_settings, _safe);
        var connection = new Connection("1", "Shop", "db", 5432, "shop \"a\";Password=x", "me", "Prefer", "password");
        connections.Save(connection);
        connections.SetPassword("1", Secret, isSaved: true);

        _settings.Values.Single().Value.Should().Contain("Shop").And.NotContain(Secret);
        connections.Named("Shop").Should().Be(connection);
        connection.ToConnectionString().Should().Be("Host=\"db\";Port=5432;Database=\"shop \"\"a\"\";Password=x\";Username=\"me\";SSL Mode=\"Prefer\"");

        connections.Save(connection with { Name = "Shop 2" });
        connections.PasswordOf("1").Should().Be(Secret);
        connections.Save(connection with { Host = "other" });
        connections.PasswordOf("1").Should().BeNull();
        _safe.Values.Should().BeEmpty();

        // One that nobody wanted to save.
        connections.SetPassword("1", Secret, isSaved: false);
        connections.PasswordOf("1").Should().Be(Secret);
        _safe.Values.Should().BeEmpty();
        connections.Delete("1");
        (connections.All.Count, connections.PasswordOf("1")).Should().Be((0, null));
    }

    [Fact, UnitTest]
    public void A_comparison_that_is_saved_is_the_one_of_VS_Code()
    {
        var connections = new Connections(_settings, _safe);
        connections.Save(new("1", "Shop é", "db", 5432, "shop", "me", "Prefer", "password"));
        var folder = Directory.CreateDirectory(Path.Combine(_workbench.Folder, "a b")).FullName;
        var file = Path.Combine(folder, "x.pgcompare.json");
        var options = new OptionValues { [Option("ignoreOwner")] = "true", [Option("lockTimeout")] = "5", [Option("excludeSchemas")] = "a,b" };
        var source = Side.Of(Path.Combine(_workbench.Folder, "é c", "Shop.pgproj"));

        var text = new CompareSession(source, Side.Of(connections.All[0]), options, ["0123456789abcdef"]).Write(file);

        text.Should().Be("""
            {
              "schemaVersion": 1,
              "source": {
                "type": "project",
                "path": "../é c/Shop.pgproj"
              },
              "target": {
                "type": "connection",
                "name": "Shop é"
              },
              "options": {
                "excludeSchemas": "a,b",
                "ignoreOwner": true,
                "lockTimeout": "5"
              },
              "excluded": [
                "0123456789abcdef"
              ]
            }

            """.ReplaceLineEndings("\n"));
        var read = CompareSession.Read(file, text, connections)!;
        (read.Source, read.Target).Should().Be((source, Side.Of(connections.All[0])));
        read.Options.ToArguments(OptionScope.Compare, OptionScope.Deploy).Should().Equal("--exclude-schemas=a,b", "--ignore-owner=true", "--lock-timeout=5");
        read.Excluded.Should().Equal("0123456789abcdef");
    }

    [Theory, UnitTest]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{ "schemaVersion": 2 }""")]
    [InlineData("""{ "schemaVersion": {} }""")]
    public void Another_file_is_not_a_comparison(string text) => CompareSession.Read("/x.json", text, new(_settings, _safe)).Should().BeNull();

    [Fact, UnitTest]
    public void What_a_comparison_does_not_know_is_left_out()
    {
        var read = CompareSession.Read("/x.json", """
            { "schemaVersion": 1, "source": { "type": "connection", "name": "nobody" }, "target": { "type": "program", "path": "a" },
              "options": { "ignoreOwner": "maybe", "lockTimeout": "-1; DROP", "transactionMode": "none", "program": "x", "replaceEnums": [] }, "excluded": [1, "--x", null, "0123456789abcdef"] }
            """, new(_settings, _safe))!;

        (read.Source, read.Target).Should().Be((null, null));
        read.Options.ToArguments(OptionScope.Compare, OptionScope.Deploy, OptionScope.Publish).Should().Equal("--transaction-mode=none");
        read.Excluded.Should().Equal("0123456789abcdef");
    }

    [Fact, UnitTest]
    public void Every_text_exists_and_is_used()
    {
        var folder = InRepository("extensions/visualstudio/PGDT.VisualStudio");
        var known = System.Xml.Linq.XDocument.Load(Path.Combine(folder, "Texts.resx")).Root!.Elements("data").Select(data => data.Attribute("name")!.Value).ToHashSet();
        var code = string.Concat(Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Concat(Directory.GetFiles(folder, "*.xaml", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).Select(File.ReadAllText));
        var used = UseOfText().Matches(code).Select(match => match.Groups.Values.Skip(1).First(group => group.Success).Value).ToHashSet();

        used.Where(name => !name.EndsWith('_')).Except(known).Should().BeEmpty();
        // Those with a prefix are for an id: of an option, of a kind.
        known.Except(used).Where(name => !name.Contains('_', StringComparison.Ordinal)).Should().BeEmpty();
        foreach (var option in DatabaseOption.All)
        {
            _ = option.Label;
            option.Choices.Should().AllSatisfy(choice => option.LabelOf(choice).Should().NotBeEmpty());
        }
    }

    [Fact, UnitTest]
    public void The_options_are_those_of_a_publish_profile()
    {
        var schema = JsonNode.Parse(File.ReadAllText(InRepository("docs/schemas/publish-profile.schema.json")))!["properties"]!.AsObject().Select(property => property.Key);

        // The dialog asks before it destroys data, each time.
        schema.Except(["$schema", "connection", "variables", "blockOnPossibleDataLoss"]).Should().BeEquivalentTo(DatabaseOption.All.Select(option => option.Name));
    }

    [Fact, UnitTest]
    public async Task A_profile_says_what_is_wrong_with_it()
    {
        var pgdt = NewPgdt();
        pgdt.Connections.Save(new("1", "Shop", "db", 5432, "shop", "me", "Prefer", "entra"));
        pgdt.Connections.Save(new("2", "Shop prod", "db", 5432, "prod", "me", "Prefer", "entra"));
        var package = Side.Of(await PackageAsync("New", "CREATE SCHEMA app;"));
        using var publication = new PublishModel(pgdt, package, Side.Of(pgdt.Connections.Named("Shop")!), new());
        var file = Path.Combine(_workbench.Folder, "x.publish.json");

        // Nobody has this connection: the one of before is maybe the wrong one.
        Load("""{ "connection": "SHOP_TEST", "onUnverifiable": "Fail", "lockTimeout": "007" }""");
        (publication.Target, publication.CanPreview).Should().Be((null, false));
        publication.Text.Should().Be("No connection has the name SHOP_TEST of the profile. Choose the target.");
        (publication.Options[Option("onUnverifiable")], publication.Options[Option("lockTimeout")]).Should().Be(("fail", "7"));

        // Another target does not change what a pipeline reads.
        publication.SetTarget(Side.Of(pgdt.Connections.Named("Shop")!));
        publication.Text.Should().Be("The profile is for SHOP_TEST.");
        publication.SaveProfile(file);
        File.ReadAllText(file).Should().Contain("SHOP_TEST").And.Contain("\"fail\"");

        // pgdt would refuse this name.
        Load("""{ "connection": "Shop" }""");
        (publication.Target?.Name, publication.Text).Should().Be(("Shop", ""));
        publication.SetTarget(Side.Of(pgdt.Connections.Named("Shop prod")!));
        publication.SaveProfile(file);
        File.ReadAllText(file).Should().Be("{}\n");
        publication.Text.Should().StartWith("The profile does not name the connection Shop prod");

        // Not a profile: nothing goes on with the options of nobody.
        foreach (var text in new[] { "[]", "{", """{ "lockTimeout": 1, "lockTimeout": 2 }""" })
        {
            Load(text);
            publication.Text.Should().Be($"{file} is not a publish profile.");
            publication.CanPreview.Should().BeFalse();
            (await publication.PreviewAsync()).Should().BeFalse();
        }

        // pgdt says what cannot be, and it stays in the file until a person changes it.
        using var script = new PublishModel(pgdt, package, Side.Of(await PackageAsync("Old", "CREATE SCHEMA other;")), new());
        File.WriteAllText(file, """{ "transactionMode": "sometimes", "excludeSchemas": [1] }""");
        script.LoadProfile(file);
        (await script.WriteScriptAsync()).Should().BeFalse();
        script.Error.Should().Contain("transactionMode cannot be \"sometimes\"");
        script.SetOption(Option("transactionMode"), "none");
        script.SetOption(Option("excludeSchemas"), "a, b");
        (await script.WriteScriptAsync()).Should().BeTrue(script.Error);
        script.Outcome.Should().Be("The script is open in the editor.");
        script.SaveProfile(file);
        JsonNode.Parse(File.ReadAllText(file))!.ToJsonString().Should().Be("""{"excludeSchemas":["a","b"],"transactionMode":"none"}""");

        void Load(string text)
        {
            File.WriteAllText(file, text);
            publication.LoadProfile(file);
        }
    }

    [Fact, UnitTest]
    public async Task Packages_are_compared_and_scripted_without_a_database()
    {
        var comparison = new CompareModel(NewPgdt());
        comparison.SetSides(Side.Of(await PackageAsync("New", "CREATE SCHEMA app; CREATE SCHEMA billing; CREATE TABLE app.orders (id int, code text);")), Side.Of(await PackageAsync("Old", "CREATE SCHEMA app; CREATE SCHEMA gone; CREATE TABLE app.orders (id int, name text);")));

        (await comparison.CompareAsync()).Should().BeTrue(comparison.Error);

        comparison.Items.Select(item => $"{item.Difference.Kind} {item.Kind} {item.Schema}|{item.Name} {item.IsSelected}").Should().BeEquivalentTo(
            "create schema |billing True", "drop schema |gone False", "alter table app|orders True");
        var table = comparison.Items.Single(item => item.Kind == "table");
        table.Risks.Select(risk => risk.Kind).Should().Contain("dataLoss");
        table.RiskNames.Should().Contain("Destroys data");
        table.Description.Should().Contain("name").And.Contain("code");
        comparison.Notes.Should().Be("To create: 1. To change: 1. To rename: 0. Only in the target: 1.");

        // The group follows its Differences.
        var schemas = comparison.Groups.Single(group => group.Items[0].Kind == "schema");
        (schemas.Title, schemas.IsSelected).Should().Be(("Schemas (2)", null));
        var changes = 0;
        comparison.PropertyChanged += (_, _) => changes++;
        schemas.IsSelected = true;
        (changes, schemas.AutomationName).Should().Be((1, "Schemas (2), selected"));
        comparison.Items.Should().OnlyContain(item => item.IsSelected);
        comparison.Publish().Options.ToArguments(OptionScope.Publish).Should().Equal("--drop-objects-not-in-source=true");
        schemas.IsExpanded = false;
        comparison.Search = "schema BILL";
        comparison.Groups.Should().ContainSingle().Which.IsExpanded.Should().BeFalse();
        comparison.Search = "";
        comparison.OnlyRisks = true;
        comparison.Groups.SelectMany(group => group.Items).Should().Contain(table).And.NotContain(item => item.Name == "billing");
        comparison.OnlyRisks = false;
        comparison.Show("alter", false);
        comparison.Groups.SelectMany(group => group.Items).Should().NotContain(table);

        table.IsSelected = false;
        await comparison.WriteScriptAsync();
        comparison.Error.Should().BeNull();
        _workbench.Shown.Single().Name.Should().Be("New.deploy.sql");
        _workbench.Shown.Single().Text.Should().Contain("CREATE SCHEMA \"billing\"").And.Contain("DROP SCHEMA \"gone\"").And.NotContain("orders");

        // The choice stays after another comparison, and in the file.
        await comparison.CompareAsync();
        comparison.Items.Single(item => item.Kind == "table").IsSelected.Should().BeFalse();
        var file = Path.Combine(_workbench.Folder, "s.pgcompare.json");
        comparison.Save(file);
        var other = new CompareModel(NewPgdt());
        other.Load(file).Should().BeTrue();
        await other.CompareAsync();
        other.Items.Single(item => item.Kind == "table").IsSelected.Should().BeFalse();

        // Another option of the comparison: the list is for something else.
        other.SetOption(Option("ignoreComments"), "true");
        other.Items.Should().BeEmpty();
        (await other.CompareAsync()).Should().BeTrue(other.Error);
    }

    [Fact, UnitTest]
    public async Task An_error_of_pgdt_is_shown()
    {
        var comparison = new CompareModel(NewPgdt());
        comparison.SetSides(Side.Of(Path.Combine(_workbench.Folder, "nothing.pgpac")), Side.Of(Path.Combine(_workbench.Folder, "nothing.pgpac")));

        (await comparison.CompareAsync()).Should().BeFalse();

        comparison.Error.Should().StartWith("pgdt could not do its work.").And.Contain("nothing.pgpac");
        (comparison.IsBusy, comparison.CanCompare).Should().Be((false, true));

        _workbench.Program = "/nowhere/pgdt";
        await comparison.CompareAsync();
        comparison.Error.Should().Be("There is no program /nowhere/pgdt.");
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task A_database_is_published_compared_and_imported(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        var pgdt = NewPgdt();
        var user = "user_" + database.Name;
        await database.ExecuteAsync($"CREATE ROLE {user} SUPERUSER LOGIN PASSWORD '{Secret}'", Token);
        var connection = Save(pgdt.Connections, database) with { User = user };
        pgdt.Connections.Save(connection);
        pgdt.Connections.SetPassword(connection.Id, Secret, isSaved: true);
        var source = Side.Of(await PackageAsync("Shop", "CREATE SCHEMA app; CREATE TABLE app.orders (id int, name text);"));

        // A profile that names the connection.
        var profile = Path.Combine(_workbench.Folder, "test.publish.json");
        File.WriteAllText(profile, """{ "connection": "Shop", /* a note */ "variables": { "a": "b" }, "lockTimeout": 7, }""");
        using var publication = new PublishModel(pgdt, source, null, new());
        publication.LoadProfile(profile);
        (publication.Target?.Connection, publication.Options[Option("lockTimeout")]).Should().Be((connection, "7"));

        (await publication.PreviewAsync()).Should().BeTrue(publication.Error);
        publication.Summary.Should().Be("Steps: 2. To create: 2. To change: 0. To rename: 0. To drop: 0.");
        publication.FailedChecks.Should().BeEmpty();
        (await publication.PublishAsync(isTry: true)).Should().BeTrue(publication.Error);
        (publication.Outcome, publication.HasChangedTarget).Should().Be(("The deployment works. Everything was cancelled.", false));

        // Somebody changes the database before the answer.
        await database.ExecuteAsync("CREATE SCHEMA app", Token);
        (await publication.PublishAsync(isTry: false)).Should().BeFalse();
        publication.Notice.Should().StartWith("What to do has changed");
        publication.Report!.Steps.Should().ContainSingle();
        (await publication.PublishAsync(isTry: false)).Should().BeTrue(publication.Error);
        publication.Outcome.Should().Be("Shop now has this structure. Steps: 1");
        publication.SetOption(Option("lockTimeout"), "0");
        publication.SaveProfile(profile);
        JsonNode.Parse(File.ReadAllText(profile))!.ToJsonString().Should().Be("""{"connection":"Shop","variables":{"a":"b"}}""");

        // What destroys data needs another agreement.
        await database.ExecuteAsync("INSERT INTO app.orders VALUES (1, 'x')", Token);
        var comparison = new CompareModel(pgdt);
        comparison.SetSides(Side.Of(await PackageAsync("Next", "CREATE SCHEMA app; CREATE TABLE app.orders (id int);")), Side.Of(connection));
        (await comparison.CompareAsync()).Should().BeTrue(comparison.Error);
        var next = comparison.Publish();
        await next.PreviewAsync();
        next.Losses.Should().ContainSingle();
        (next.CanTry, next.CanPublish).Should().Be((true, false));
        next.AcceptsDataLoss = true;
        (await next.PublishAsync(isTry: false)).Should().BeTrue(next.Error);
        (await comparison.CompareAsync()).Should().BeTrue(comparison.Error);
        (comparison.Items.Count, comparison.Notes).Should().Be((0, "Both sides have the same structure."));

        var import = new ImportModel(pgdt) { Connection = connection, Folder = _workbench.Folder, Name = "Copy" };
        (await import.RunAsync()).Should().BeTrue(import.Error);
        File.Exists(import.Project).Should().BeTrue();
        import.Outcome.Should().StartWith("The project Copy has ");
        import.IsComplete.Should().BeTrue(string.Join("; ", import.Unsupported));
        File.ReadAllText(Path.Combine(_workbench.Folder, "Copy", "app", "Tables", "orders.sql")).Should().Contain("CREATE TABLE app.orders");

        // The password went to pgdt, and nowhere else.
        string.Concat(_workbench.Lines).Should().Contain("pgdt publish").And.NotContain(Secret);
        foreach (var file in Directory.GetFiles(_workbench.Folder, "*", SearchOption.AllDirectories).Where(file => !file.EndsWith(".pgpac", StringComparison.Ordinal)))
        {
            File.ReadAllText(file).Should().NotContain(Secret);
        }

        await database.ExecuteAsync($"DROP OWNED BY {user}; DROP ROLE {user}", Token);
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task A_deployment_says_where_it_stopped_and_can_be_cancelled(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await database.ExecuteAsync("CREATE TABLE t (a text); INSERT INTO t VALUES ('x')", Token);
        var pgdt = NewPgdt();
        var target = Side.Of(Save(pgdt.Connections, database));
        using var wrong = new PublishModel(pgdt, Side.Of(await PackageAsync("Wrong", "CREATE SCHEMA first; CREATE TABLE t (a text, CONSTRAINT short CHECK (a = 'y'));")), target, new());
        (await wrong.PreviewAsync()).Should().BeTrue(wrong.Error);
        (await wrong.PublishAsync(isTry: false)).Should().BeFalse();
        wrong.Error.Should().StartWith("The deployment stopped at the step ").And.Contain("short");

        // Someone has the table: the deployment waits.
        await using var other = await database.OpenConnectionAsync(Token);
        await using var transaction = await other.BeginTransactionAsync(Token);
        await using (var command = new NpgsqlCommand("LOCK t", other))
        {
            await command.ExecuteNonQueryAsync(Token);
        }

        using var slow = new PublishModel(pgdt, Side.Of(await PackageAsync("Slow", "CREATE TABLE t (a text, b int);")), target, new());
        (await slow.PreviewAsync()).Should().BeTrue(slow.Error);
        _workbench.Lines.Clear();
        var publishing = slow.PublishAsync(isTry: false);
        while (!_workbench.Lines.ToArray().Any(line => line.StartsWith("pgdt publish", StringComparison.Ordinal)))
        {
            await Task.Delay(50, Token);
        }

        (await slow.PreviewAsync()).Should().BeFalse("one thing goes on at a time");
        slow.Cancel();
        (await publishing.WaitAsync(TimeSpan.FromSeconds(20), Token)).Should().BeFalse();
        (slow.Notice, slow.HasChangedTarget, slow.Error).Should().Be(("The deployment to Shop was cancelled. The steps that it had committed stay: compare again to see them.", true, null));

        // PostgreSQL stopped too: it would do the change as soon as the table is free.
        await using var waiting = new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'", other);
        (await waiting.ExecuteScalarAsync(Token)).Should().Be(0L);
    }

    [Fact, BuildTest]
    public async Task A_project_takes_the_changes_of_the_other_side()
    {
        // A real project, with the SDK of 'eng/build.sh local-feed'.
        var feed = Path.GetFullPath(InRepository("artifacts/local-feed"));
        var version = Path.GetFileNameWithoutExtension(Directory.GetFiles(feed, "PGDT.Sdk.*.nupkg").MaxBy(File.GetLastWriteTimeUtc)!)["PGDT.Sdk.".Length..];
        File.WriteAllText(Path.Combine(_workbench.Folder, "nuget.config"), $"""
            <configuration>
              <config><add key="globalPackagesFolder" value="packages" /></config>
              <packageSources><clear /><add key="local-feed" value="{feed}" /></packageSources>
            </configuration>
            """);
        var folder = Directory.CreateDirectory(Path.Combine(_workbench.Folder, "Project")).FullName;
        var project = Path.Combine(folder, "Project.pgproj");
        File.WriteAllText(project, $"""<Project Sdk="PGDT.Sdk/{version}"><PropertyGroup><PostgresVersion>15</PostgresVersion></PropertyGroup></Project>""");
        File.WriteAllText(Path.Combine(folder, "t.sql"), "CREATE TABLE t (a int);\n");
        var comparison = new CompareModel(NewPgdt());
        comparison.SetSides(Side.Of(await PackageAsync("Next", "CREATE TABLE t (a bigint);")), Side.Of(project));
        (await comparison.CompareAsync()).Should().BeTrue(comparison.Error);
        (comparison.CanDeploy, comparison.CanUpdateProject).Should().Be((false, true));

        (await comparison.UpdateProjectAsync(_ => Task.FromResult(false))).Should().BeFalse();
        File.ReadAllText(Path.Combine(folder, "t.sql")).Should().Contain("a int");
        IReadOnlyList<FileChange> shown = [];
        (await comparison.UpdateProjectAsync(files =>
        {
            shown = files;
            return Task.FromResult(true);
        })).Should().BeTrue(comparison.Error);

        shown.Should().ContainSingle().Which.Change.Should().Be("alter");
        File.ReadAllText(Path.Combine(folder, "t.sql")).Should().Contain("a bigint");
        (await comparison.CompareAsync()).Should().BeTrue(comparison.Error);
        comparison.Items.Should().BeEmpty();
    }

    [GeneratedRegex("""Texts\.(?:Get|Find)\("(\w+)"|\bGet\(nameof\((?:Texts\.)?(\w+)|\{\w+:Text (\w+)\}|Localized\w+\(nameof\(Texts\.(\w+)""")]
    private static partial Regex UseOfText();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string InRepository(string path, [CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "..", path);

    private static DatabaseOption Option(string name) => DatabaseOption.All.Single(option => option.Name == name);

    private static string PasswordOf(PostgresDatabase database) => new NpgsqlConnectionStringBuilder(database.ConnectionString).Password!;

    private static Connection Save(Connections connections, PostgresDatabase database)
    {
        var parts = new NpgsqlConnectionStringBuilder(database.ConnectionString);
        var connection = new Connection("1", "Shop", parts.Host!, parts.Port, parts.Database!, parts.Username!, "Prefer", "password");
        connections.Save(connection);
        connections.SetPassword("1", PasswordOf(database), isSaved: true);
        return connection;
    }

    private Pgdt NewPgdt() => new(_workbench, new(_settings, _safe));

    /// <summary>A project, as a manifest: pgdt reads one without MSBuild.</summary>
    private string Write(string name, params string[] scripts)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_workbench.Folder, name)).FullName;
        for (var index = 0; index < scripts.Length; index++)
        {
            File.WriteAllText(Path.Combine(folder, $"{index}.sql"), scripts[index] + "\n");
        }

        var manifest = Path.Combine(folder, name + ".json");
        File.WriteAllText(manifest, JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            projectDirectory = folder,
            output = name + ".pgpac",
            name,
            version = "1.0.0",
            properties = new { postgresVersion = 15 },
            items = scripts.Select((_, index) => new { kind = "build", path = $"{index}.sql" }),
            references = Array.Empty<object>(),
        }));
        return manifest;
    }

    private async Task<string> PackageAsync(string name, string script)
    {
        var manifest = Write(name, script);
        Pgdt.Check(await NewPgdt().RunAsync<Result>(["compile", "--manifest", manifest], []));
        return Path.ChangeExtension(manifest, ".pgpac");
    }

    private sealed class Workbench : IWorkbench
    {
        public string Program { get; set; } = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "PGDT.Cli.exe" : "PGDT.Cli");

        public string Folder { get; } = Directory.CreateTempSubdirectory("pgdt é ").FullName;

        public string Language => "en-US";

        public List<(string Name, string Text)> Shown { get; } = [];

        public List<string> Lines { get; } = [];

        public Task SaveAllAsync() => Task.CompletedTask;

        public Task<string?> AskPasswordAsync(Connection connection) => Task.FromResult<string?>(null);

        public Task ShowTextAsync(string name, string text)
        {
            Shown.Add((name, text));
            return Task.CompletedTask;
        }

        public void Log(string line) => Lines.Add(line);
    }

    private sealed class Texts : ITextStore
    {
        public Dictionary<string, string> Values { get; } = [];

        public string? Get(string key) => Values.GetValueOrDefault(key);

        public void Set(string key, string value) => Values[key] = value;

        public void Remove(string key) => Values.Remove(key);
    }
}
