using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using NJsonSchema;
using PGDT.Package;

namespace PGDT.Cli.Tests;

/// <summary>What programs rely on: names, formats and exit codes.</summary>
public sealed class ContractTests(PostgresFixture postgres) : IDisposable
{
    private static readonly string Schemas = Path.Combine(RepositoryRoot(), "docs", "schemas");

    private readonly string _directory = Directory.CreateTempSubdirectory("pgdt contract ").FullName;
    private readonly Dictionary<string, string> _environment = [];

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    public static TheoryData<string, string> Commands => new()
    {
        { "compile", "compile --manifest project.json" },
        { "compare", "compare --source New.pgpac --target Old.pgpac" },
        { "script", "script --source New.pgpac --target Old.pgpac" },
        { "report", "report --source New.pgpac --target Old.pgpac" },
        { "update-project", "update-project --project project.json --source New.pgpac --yes" },
        { "refactor-rename", "refactor rename --project project.json --element t --to u" },
        { "refactor-list", "refactor list --project project.json" },
        { "refactor-prune", "refactor prune --project project.json --all --yes" },
        { "version", "version" },
    };

    [Theory, UnitTest]
    [MemberData(nameof(Commands))]
    public async Task Json_and_sarif_follow_their_schemas(string schema, string command)
    {
        WriteFiles();
        if (schema is "refactor-list" or "refactor-prune")
        {
            Run("refactor rename --project project.json --element t --to other").Code.Should().Be(ExitCode.Success);
        }

        await CheckAsync(schema, command, ExitCode.Success);
        await CheckSarifAsync(command);

        // A command that cannot start says why in the same way.
        await CheckAsync(schema, command + " --nope", ExitCode.ToolFailure, isWhole: false);
        await CheckSarifAsync(command + " --nope", "PGDT0004");
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task Json_of_commands_with_a_database_follows_its_schema(int version)
    {
        var token = TestContext.Current.CancellationToken;
        WriteFiles();
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync("CREATE SCHEMA audit; CREATE TABLE audit.log AS SELECT 1 AS id; CREATE EXTENSION hstore SCHEMA public", token);
        string[] connection = ["--connection", database.ConnectionString], target = ["--source", "New.pgpac", "--target", database.ConnectionString];

        await CheckAsync("extract", ["extract", .. connection, "--output-file", "Shop.pgpac"], ExitCode.Success);
        await CheckAsync("extract", ["extract", .. connection, "--output-file", "project.json/Shop.pgpac"], ExitCode.ToolFailure, isWhole: false);
        var pack = await CheckAsync("catalog-extract", ["catalog", "extract", .. connection, "--extension=hstore", "--output-file=packs/hstore.json"], ExitCode.Success);
        pack.GetProperty("pack").GetProperty("extension").GetString().Should().Be("hstore");
        using (var stream = File.OpenRead(Path.Combine(_directory, "packs", "hstore.json")))
        {
            Catalogs.CatalogPackFormat.Read(stream).Info.PostgresVersion.Should().Be(version);
        }

        (await CheckAsync("catalog-extract", ["catalog", "extract", .. connection, "--extension=nothing", "--output-file=x.json"], ExitCode.ToolFailure, isWhole: false))
            .GetProperty("diagnostics")[0].GetProperty("code").GetString().Should().Be("PGDT0029");

        var imported = await CheckAsync("import", ["import", .. connection, "--output-directory", "Imported"], ExitCode.Success);
        imported.GetProperty("files")[0].GetProperty("path").GetString().Should().Be(imported.GetProperty("project").GetString()).And.Be("Imported/Imported.pgproj");
        await CheckAsync("import", ["import", .. connection, "--output-directory", "Imported"], ExitCode.ToolFailure, isWhole: false);

        Outcome(await CheckAsync("publish", ["publish", .. target, "--drop-objects-not-in-source"], ExitCode.DataLossBlocked)).Should().Be("blocked 0");
        Outcome(await CheckAsync("publish", ["publish", .. target, "--dry-run"], ExitCode.Success)).Should().Be("tried 3");
        Outcome(await CheckAsync("publish", ["publish", .. target], ExitCode.Success)).Should().Be("published 3");
        Outcome(await CheckAsync("publish", ["publish", .. target], ExitCode.Success)).Should().Be("nothingToDo 0");
        (await CheckAsync("report", ["report", .. target], ExitCode.Success)).GetProperty("steps").GetArrayLength().Should().Be(0);

        static string Outcome(JsonElement result) => $"{result.GetProperty("outcome").GetString()} {result.GetProperty("lastStep").GetInt32()}";
    }

    [Fact, UnitTest]
    public async Task A_result_goes_to_a_file_even_when_the_command_fails()
    {
        WriteFiles();

        var (code, output, error) = Run("compare --source New.pgpac --target nothing.pgpac --output json --output-file out/result.json");

        (code, output).Should().Be((ExitCode.ToolFailure, ""));
        error.Should().StartWith("pgdt: error PGDT0016: ");
        var json = await File.ReadAllTextAsync(Path.Combine(_directory, "out", "result.json"), TestContext.Current.CancellationToken);
        (await ReadSchemaAsync("result")).Validate(json).Should().BeEmpty();
    }

    [Theory, UnitTest]
    [InlineData("compare --source New.pgpac --target New.pgpac --output json --output-file")]
    [InlineData("script --source New.pgpac --target New.pgpac --output-file")]
    [InlineData("script --source New.pgpac --target New.pgpac --output sarif --output-file")]
    public void A_file_that_cannot_be_is_an_error_and_not_a_crash(string command)
    {
        WriteFiles();

        var (code, _, error) = Run([.. command.Split(' '), Path.GetPathRoot(_directory)!]);

        code.Should().Be(ExitCode.ToolFailure);
        error.Should().StartWith("pgdt: error PGDT0006: ").And.NotContain("   at ");
    }

    [Fact, UnitTest]
    public void What_has_no_place_is_in_sarif_with_the_file_of_the_command()
    {
        WriteFiles();

        PlaceOf("compare --source New.pgpac --target nothing.pgpac").Should().Be("New.pgpac");
        PlaceOf("compare --source nothing.pgpac --target New.pgpac").Should().Be(".");

        string? PlaceOf(string command) => JsonElement.Parse(Run(command + " --output sarif").Output).GetProperty("runs")[0].GetProperty("results")[0]
            .GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString();
    }

    [Fact, UnitTest]
    public void The_diagnostics_of_sarif_say_where_they_are()
    {
        WriteFiles();
        File.WriteAllText(Path.Combine(_directory, "sub dir", "é.sql"), "CREATE TABLE t (id int);\nDROP TABLE {x};\nCREATE VIEW v AS SELECT nothing FROM t;");

        var (code, output, _) = Run("compile --manifest project.json --output sarif --locale qps-ploc");

        code.Should().Be(ExitCode.ProjectErrors);
        Snapshot.Json(output.Replace(CommandLineTool.ToolVersion, "VERSION", StringComparison.Ordinal));
    }

    [Theory, UnitTest]
    [InlineData("compile --manifest project.json", 0)]
    [InlineData("compile --manifest wrong.json", 1)]
    [InlineData("compile --manifest nothing.json", 4)]
    [InlineData("compare --source New.pgpac --target Old.pgpac", 0)]
    [InlineData("compare --source New.pgpac --target Old.pgpac --fail-on-diff", 2)]
    [InlineData("compare --source New.pgpac --target New.pgpac --fail-on-diff", 0)]
    [InlineData("compare --source New.pgpac", 4)]
    [InlineData("script --source New.pgpac --target Old.pgpac --output-file project.json/x.sql", 4)]
    [InlineData("report --source New.pgpac --target nothing.pgpac", 4)]
    [InlineData("publish --source New.pgpac --target Old.pgpac", 4)]
    [InlineData("refactor list --project wrong.json", 0)]
    [InlineData("nothing", 4)]
    [InlineData("", 4)]
    [InlineData("--help", 0)]
    [InlineData("--version", 0)]
    public void Exit_codes_never_change(string command, int expected)
    {
        WriteFiles();

        ((int)Run(command).Code).Should().Be(expected);
    }

    [Fact, UnitTest]
    public void Only_a_terminal_has_colors_and_quiet_only_has_errors()
    {
        WriteFiles();
        const string Warning = "compile --manifest warning.json", Error = "compile --manifest wrong.json";

        Run(Warning, isTerminal: true).Error.Should().StartWith("\e[33mw.sql(1,1): warning PGDT1012: ").And.EndWith("\e[0m" + Environment.NewLine);
        Run(Error, isTerminal: true).Error.Should().StartWith("\e[31m");
        Run(Warning).Error.Should().StartWith("w.sql(1,1): warning");
        Run(Warning + " --no-color", isTerminal: true).Error.Should().StartWith("w.sql(1,1): warning");
        _environment["NO_COLOR"] = "1";
        Run(Warning, isTerminal: true).Error.Should().StartWith("w.sql(1,1): warning");

        Run(Warning + " --verbosity quiet").Error.Should().BeEmpty();
        Run(Error + " --verbosity quiet").Error.Should().Contain("error PGDT");
        Run("refactor prune --project project.json --all --verbosity=quiet").Output.Should().BeEmpty();
    }

    [Fact, UnitTest]
    public void Some_differences_can_be_chosen()
    {
        WriteFiles();
        using var all = JsonDocument.Parse(Run("compare --source New.pgpac --target Old.pgpac --output json").Output);
        var ids = all.RootElement.GetProperty("differences").EnumerateArray().ToDictionary(item => item.GetProperty("element").GetString()!, item => item.GetProperty("id").GetString()!);
        ids.Keys.Should().Equal("schema:app", "schema:billing", "table:app.orders");

        var (code, output, error) = Run($"report --source New.pgpac --target Old.pgpac --include {ids["table:app.orders"]} --output json");
        code.Should().Be(ExitCode.Success);
        error.Should().Contain("info PGDT5007: The schema app is also deployed, because the table app.orders needs it.");
        using var report = JsonDocument.Parse(output);
        report.RootElement.GetProperty("steps").EnumerateArray().Select(step => step.GetProperty("element").GetString()).Should().Equal("schema:app", "table:app.orders");
        report.RootElement.GetProperty("selection").GetProperty("added").EnumerateArray().Should().ContainSingle().Which.GetProperty("difference").GetString().Should().Be(ids["schema:app"]);

        File.WriteAllText(Path.Combine(_directory, "selection.json"), $$"""{ "schemaVersion": 1, "exclude": ["{{ids["schema:app"]}}"] }""");
        (code, output, error) = Run("script --source New.pgpac --target Old.pgpac --selection-file selection.json");
        code.Should().Be(ExitCode.Success);
        error.Should().Contain("warning PGDT5008: The table app.orders is not deployed, because it needs the schema app, which is excluded or left out.");
        output.Should().Contain("-- Only some of the differences").And.Contain("CREATE SCHEMA \"billing\"").And.NotContain("orders");

        Run("report --source New.pgpac --target Old.pgpac --exclude 0000000000000000").Should().Match<(ExitCode Code, string, string Error)>(
            result => result.Code == ExitCode.ToolFailure && result.Error.Contains("error PGDT5006: ", StringComparison.Ordinal));
    }

    [Theory, UnitTest]
    [InlineData("{", "It must be a JSON object")]
    [InlineData("[]", "It must be a JSON object")]
    [InlineData("""{ "schemaVersion": 2 }""", "It must be a JSON object")]
    [InlineData("""{ "schemaVersion": 1, "includes": ["a"] }""", "It must be a JSON object")]
    [InlineData("""{ "schemaVersion": 1, "include": [1] }""", "It must be a JSON object")]
    [InlineData("""{ "schemaVersion": 1, "include": [] }""", "Its list include is empty")]
    [InlineData(null, "The file cannot be read.")]
    public void A_wrong_selection_file_deploys_nothing(string? content, string expected)
    {
        WriteFiles();
        if (content is not null)
        {
            File.WriteAllText(Path.Combine(_directory, "selection.json"), content);
        }

        var (code, output, error) = Run("script --source New.pgpac --target Old.pgpac --selection-file selection.json");

        (code, output).Should().Be((ExitCode.ToolFailure, ""));
        error.Should().Contain("error PGDT0028: ").And.Contain(expected);
    }

    [Fact, UnitTest]
    public void A_token_of_entra_is_never_shown_and_needs_an_encrypted_connection()
    {
        WriteFiles();
        var credential = new FakeCredential("t0ken");
        const string Command = "extract --auth entra --output-file x.pgpac --connection Host=localhost;Port=1;Username=me";

        var (code, _, error) = Run(Command, credential: credential);
        code.Should().Be(ExitCode.ToolFailure);
        error.Should().Contain("error PGDT0010: ").And.NotContain("t0ken");
        credential.Scopes.Should().Equal("https://ossrdbms-aad.database.windows.net/.default");

        Run(Command + ";SslMode=Prefer", credential: credential).Error.Should().Contain("error PGDT0027: ");
        Run(Command + ";SslMode=Require", credential: credential).Error.Should().Contain("error PGDT0010: ");
        Run(Command + " --password-stdin", credential: credential).Error.Should().Contain("--auth entra takes no password");
        Run(Command.Replace("entra", "kerberos", StringComparison.Ordinal), credential: credential).Error.Should().Contain("--auth cannot be kerberos.");
        Run(Command, credential: new FakeCredential(null)).Error.Should().Contain("error PGDT0026: PGDT cannot get a token of Microsoft Entra ID. Nobody is signed in. Try az login.");
    }

    [Fact, IntegrationTest]
    public async Task A_token_of_entra_is_the_password()
    {
        await using var database = await postgres.CreateDatabaseAsync(18, cancellationToken: TestContext.Current.CancellationToken);
        var settings = new Npgsql.NpgsqlConnectionStringBuilder(database.ConnectionString);
        var credential = new FakeCredential(settings.Password!);
        settings.Password = null;

        // The server of the tests has no certificate: it refuses only after the token was asked for.
        settings.SslMode = Npgsql.SslMode.Require;
        var (code, _, error) = Run(["extract", "--auth=entra", "--output-file=x.pgpac", "--connection", settings.ConnectionString], credential: credential);

        code.Should().Be(ExitCode.ToolFailure);
        error.Should().Contain("error PGDT0010: ").And.ContainEquivalentOf("SSL");
        credential.Scopes.Should().NotBeEmpty();
    }

    private Task<JsonElement> CheckAsync(string schema, string command, ExitCode expected, bool isWhole = true) => CheckAsync(schema, command.Split(' '), expected, isWhole);

    private async Task<JsonElement> CheckAsync(string schema, string[] command, ExitCode expected, bool isWhole = true)
    {
        var (code, output, error) = Run([.. command, "--output=json"]);

        code.Should().Be(expected, error);
        (await ReadSchemaAsync(schema + "-result")).Validate(output).Should().BeEmpty();
        (await ReadSchemaAsync("result")).Validate(output).Should().BeEmpty();
        var json = JsonElement.Parse(output);
        (json.EnumerateObject().Count() > 2).Should().Be(isWhole);
        return json;
    }

    private async Task CheckSarifAsync(string command, params string[] codes)
    {
        var (_, output, _) = Run(command + " --output sarif");

        (await JsonSchema.FromFileAsync(Path.Combine(AppContext.BaseDirectory, "sarif-2.1.0.json"), TestContext.Current.CancellationToken)).Validate(output).Should().BeEmpty();
        var results = JsonElement.Parse(output).GetProperty("runs")[0].GetProperty("results");
        results.EnumerateArray().Select(result => result.GetProperty("ruleId").GetString()).Where(code => codes.Length > 0 || code is null).Should().Equal(codes);
    }

    private static Task<JsonSchema> ReadSchemaAsync(string name) =>
        JsonSchema.FromFileAsync(Path.Combine(Schemas, name + ".schema.json"), TestContext.Current.CancellationToken);

    private static string RepositoryRoot([System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));

    private void WriteFiles()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "sub dir"));
        File.WriteAllText(Path.Combine(_directory, "sub dir", "é.sql"), "CREATE TABLE t (id int);");
        File.WriteAllText(Path.Combine(_directory, "x.sql"), "CREATE NOTHING;");
        File.WriteAllText(Path.Combine(_directory, "w.sql"), "SET work_mem = 1;");
        WriteManifest("project", "sub dir/é.sql");
        WriteManifest("wrong", "x.sql");
        WriteManifest("warning", "w.sql");
        WritePackage("Old");
        WritePackage("New", "CREATE SCHEMA app; CREATE SCHEMA billing; CREATE TABLE app.orders (id int);");

        void WriteManifest(string name, string script)
        {
            File.WriteAllText(Path.Combine(_directory, name + ".refactorlog.json"), """{ "formatVersion": 1, "operations": [] }""");
            File.WriteAllText(Path.Combine(_directory, name + ".json"), $$"""
                { "schemaVersion": 1, "output": "{{name}}.pgpac", "items": [ { "kind": "build", "path": "{{script}}" }, { "kind": "refactorlog", "path": "{{name}}.refactorlog.json" } ] }
                """);
        }
    }

    private void WritePackage(string name, string script = "")
    {
        var compilation = Compilation.ProjectCompilation.Create(Elements.ElementKinds.All, new() { PostgresVersion = 15 })
            .WithAddedFile("a.sql", Text.SourceText.From(script));
        File.WriteAllBytes(Path.Combine(_directory, name + ".pgpac"), PackageWriter.Write(new()
        {
            Name = name,
            Version = "1.0.0",
            PostgresVersion = 15,
            SearchPath = ["public"],
            Model = compilation.GetResult(TestContext.Current.CancellationToken).Model,
        }));
    }

    private (ExitCode Code, string Output, string Error) Run(string command, bool isTerminal = false, TokenCredential? credential = null) =>
        Run(command.Split(' ', StringSplitOptions.RemoveEmptyEntries), isTerminal, credential);

    private (ExitCode Code, string Output, string Error) Run(string[] arguments, bool isTerminal = false, TokenCredential? credential = null)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = new CommandLineTool(output, error, TextReader.Null, _directory, _environment.GetValueOrDefault, isTerminal, credential is null ? null : () => credential)
            .Run(arguments, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }

    private sealed class FakeCredential(string? token) : TokenCredential
    {
        public List<string> Scopes { get; } = [];

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Scopes.AddRange(requestContext.Scopes);
            return token is null ? throw new CredentialUnavailableException("Nobody is signed in.\nTry az login.") : new(token, DateTimeOffset.MaxValue);
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(GetToken(requestContext, cancellationToken));
    }
}
