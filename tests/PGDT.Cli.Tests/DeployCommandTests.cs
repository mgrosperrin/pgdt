using System.Text;
using System.Text.Json;
using PGDT.Core.Modeling;
using PGDT.Elements.Schemas;
using PGDT.Package;

namespace PGDT.Cli.Tests;

public sealed class DeployCommandTests(PostgresFixture postgres) : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("pgdt cli é ").FullName;
    private readonly Dictionary<string, string> _environment = [];

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact, UnitTest]
    public void A_script_and_a_report_are_made_without_a_database()
    {
        WritePackage("Shop.pgpac", ["app", "new"], after: "INSERT INTO app.t VALUES ('${Name}')");
        WritePackage("Old.pgpac", ["app", "old"]);

        var (code, output, error) = Run("", "script", "--source=Shop.pgpac", "--target=Old.pgpac", "--var", "Name=a=b", "--drop-objects-not-in-source");
        (code, error).Should().Be((ExitCode.Success, ""));
        output.Should().Contain("DROP SCHEMA \"old\";").And.Contain("CREATE SCHEMA \"new\";").And.Contain("INSERT INTO app.t VALUES ('a=b')");

        // The script is for psql: always in English. The report is for people.
        Run("", "script", "--source=Shop.pgpac", "--target=Old.pgpac", "--var", "Name=a=b", "--drop-objects-not-in-source=true", "--locale=qps-ploc", "--output-file=out/deploy.sql").Output.Should().BeEmpty();
        File.ReadAllText(Path.Combine(_directory, "out", "deploy.sql")).Should().Be(output);
        (code, output, _) = Run("", "report", "--source=Shop.pgpac", "--target=Old.pgpac", "--var=Name=b", "--locale=qps-ploc");
        code.Should().Be(ExitCode.Success);
        output.Should().StartWith("[").And.NotContain("Create");

        (code, output, _) = Run("", "report", "--source=Shop.pgpac", "--target=Old.pgpac", "--var=Name=b", "--output=json");
        code.Should().Be(ExitCode.Success);
        var report = JsonElement.Parse(output);
        report.GetProperty("steps").EnumerateArray().Select(step => step.GetProperty("type").GetString()).Should().Equal("operation", "postDeployment");
        report.GetProperty("kept")[0].GetProperty("element").GetString().Should().Be("schema:old");

        // A problem is in the report too.
        (code, output, error) = Run("", "report", "--source=Shop.pgpac", "--target=Old.pgpac");
        code.Should().Be(ExitCode.ToolFailure);
        output.Should().Contain("PGDT4008");
        error.Should().Contain("error PGDT4008: ");
        (code, output, _) = Run("", "script", "--source=Shop.pgpac", "--target=Old.pgpac");
        (code, output).Should().Be((ExitCode.ToolFailure, ""));
    }

    [Theory, UnitTest]
    [InlineData("--var=Name", "--var")]
    [InlineData("--var=a-b=c", "--var")]
    [InlineData("--transaction-mode=both", "--transaction-mode cannot be both")]
    [InlineData("--lock-timeout=soon", "--lock-timeout cannot be soon")]
    [InlineData("--block-on-possible-data-loss=maybe", "--block-on-possible-data-loss cannot be maybe")]
    [InlineData("--profile=nothere.json", "nothere.json")]
    [InlineData("--dry-run", "--dry-run")]
    public void A_wrong_option_is_an_error(string option, string message)
    {
        WritePackage("Shop.pgpac", ["app"]);

        var (code, output, error) = Run("", "script", "--source=Shop.pgpac", "--target=Shop.pgpac", option);

        (code, output).Should().Be((ExitCode.ToolFailure, ""));
        error.Should().Contain("error PGDT00").And.Contain(message);
    }

    [Fact, UnitTest]
    public void A_target_is_needed()
    {
        WritePackage("Shop.pgpac", ["app"]);
        File.WriteAllText(Path.Combine(_directory, "p.json"), """{ "connection": "SHOP_DB" }""");

        Run("", "script", "--source=Shop.pgpac").Error.Should().Contain("PGDT0004").And.Contain("--target");
        Run("", "publish", "--source=Shop.pgpac", "--target=Shop.pgpac").Should().Match<(ExitCode Code, string Output, string Error)>(result => result.Code == ExitCode.ToolFailure && result.Error.Contains("PGDT0004", StringComparison.Ordinal));
        Run("", "publish", "--source=Shop.pgpac", "--profile=p.json").Error.Should().Contain("PGDT0017").And.Contain("SHOP_DB");

        // Its content is never shown.
        _environment["SHOP_DB"] = "Hots=me;Password=hunter2";
        Run("", "publish", "--source=Shop.pgpac", "--profile=p.json").Error.Should().Contain("PGDT0009").And.NotContain("hunter2");
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task A_package_is_published(int version)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync("CREATE SCHEMA app; CREATE SCHEMA old; CREATE TABLE app.log (text text)", token);
        WritePackage("Shop.pgpac", ["app", "new"], before: "INSERT INTO app.log VALUES ('before')", after: "INSERT INTO app.log VALUES ('${Secret}'); CREATE CONVERSION new.t FOR 'LATIN1' TO 'UTF8' FROM iso8859_1_to_utf8");
        File.WriteAllText(Path.Combine(_directory, "p.json"), """{ "connection": "SHOP_DB", "variables": { "Secret": "x" }, "dropObjectsNotInSource": true, "excludeObjects": ["app.log"] }""");
        _environment["SHOP_DB"] = database.ConnectionString;
        string[] publish = ["publish", "--source=Shop.pgpac", "--profile=p.json", "--var=Secret=hunter2"];

        // Tried, and cancelled.
        var (code, output, error) = Run("", [.. publish, "--dry-run"]);
        code.Should().Be(ExitCode.Success, error);
        (await database.ScalarAsync<long>("SELECT count(*) FROM app.log", token)).Should().Be(0);
        (await SchemasAsync()).Should().Be("app,old,public");

        (code, output, error) = Run("", publish);
        code.Should().Be(ExitCode.Success, error);
        output.ReplaceLineEndings("\n").Split('\n').Should().StartWith(["1/4 Run the pre-deployment script before.sql", "2/4 Drop the schema old"]);
        (await database.ScalarAsync<string>("SELECT string_agg(text, ',') FROM app.log", token)).Should().Be("before,hunter2");
        (await SchemasAsync()).Should().Be("app,new,public");

        // The value of a variable and the password stay secret. The password of the test server is an ordinary word.
        var password = $"p{Guid.NewGuid():N}";
        var report = Run("", "report", "--source=Shop.pgpac", "--profile=p.json", "--var=Secret=hunter2", "--output=json");
        report.Code.Should().Be(ExitCode.Success, report.Error);
        _environment["SHOP_DB"] = new Npgsql.NpgsqlConnectionStringBuilder(database.ConnectionString) { Password = password, Username = "nobody" }.ToString();
        var refused = Run("", publish);
        refused.Code.Should().Be(ExitCode.ToolFailure);
        _environment["SHOP_DB"] = database.ConnectionString;
        foreach (var text in new[] { output, error, report.Output, report.Error, refused.Output, refused.Error })
        {
            text.Should().NotContain("hunter2").And.NotContain(password);
        }

        // new.t is there already: everything is cancelled, and the value is not in the message.
        (code, output, error) = Run("", publish);
        code.Should().Be(ExitCode.ToolFailure);
        error.Should().Contain("PGDT4010").And.Contain("Nothing was changed.").And.NotContain("hunter2");
        (await database.ScalarAsync<long>("SELECT count(*) FROM app.log", token)).Should().Be(2);

        // Without scripts, there is nothing to do.
        WritePackage("Bare.pgpac", ["app", "new"]);
        Run("", "publish", "--source=Bare.pgpac", "--target", database.ConnectionString).Code.Should().Be(ExitCode.Success);
        Run("", "compare", "--source=Bare.pgpac", "--target", database.ConnectionString, "--fail-on-diff", "--exclude-objects=app.log").Code.Should().Be(ExitCode.Success);

        async Task<string?> SchemasAsync() => await database.ScalarAsync<string>(
            "SELECT string_agg(nspname, ',' ORDER BY nspname) FROM pg_namespace WHERE nspname !~ '^pg_' AND nspname <> 'information_schema'", token);
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task Data_is_not_destroyed_without_consent(int version)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync("CREATE EXTENSION hstore; CREATE TABLE member (id int); INSERT INTO member VALUES (1); ALTER EXTENSION hstore ADD TABLE member; CREATE OPERATOR CLASS t FOR TYPE hstore USING btree AS FUNCTION 1 hstore_cmp(hstore, hstore)", token);
        WritePackage("Shop.pgpac", ["public"]);
        string[] publish = ["publish", "--source=Shop.pgpac", "--target", database.ConnectionString, "--drop-objects-not-in-source"];

        var (code, _, error) = Run("", publish);
        code.Should().Be(ExitCode.DataLossBlocked, error);
        error.Should().Contain("error PGDT4002: ").And.NotContain("PGDT4001");
        (await database.ScalarAsync<long>("SELECT count(*) FROM member", token)).Should().Be(1);

        // PostgreSQL still protects what PGDT does not know yet.
        (code, _, error) = Run("", [.. publish, "--block-on-possible-data-loss=false"]);
        code.Should().Be(ExitCode.ToolFailure);
        error.Should().Contain("PGDT4010").And.Contain("Nothing was changed.");
        (await database.ScalarAsync<long>("SELECT count(*) FROM member", token)).Should().Be(1);

        await database.ExecuteAsync("DROP OPERATOR FAMILY t USING btree CASCADE", token);
        Run("", [.. publish, "--block-on-possible-data-loss=false"]).Code.Should().Be(ExitCode.Success);
        (await database.ScalarAsync<long>("SELECT count(*) FROM pg_extension WHERE extname = 'hstore'", token)).Should().Be(0);
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task A_rename_that_cannot_run_is_explained(int version)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync("CREATE TABLE a (id int, old int); INSERT INTO a VALUES (1, 1)", token);
        File.WriteAllText(Path.Combine(_directory, "a.sql"), "CREATE TABLE b (id int);");
        File.WriteAllText(Path.Combine(_directory, "p.refactorlog.json"), """
            { "formatVersion": 1, "operations": [ { "id": "0197a2f4-0000-7000-8000-000000000001", "time": "2026-01-01T00:00:00Z", "operation": "rename", "kind": "table", "from": "public.a", "to": "public.b" } ] }
            """);
        File.WriteAllText(Path.Combine(_directory, "p.json"), """{ "schemaVersion": 1, "output": "p.pgpac", "items": [ { "kind": "build", "path": "a.sql" }, { "kind": "refactorlog", "path": "p.refactorlog.json" } ] }""");
        Run("", "compile", "--manifest=p.json").Code.Should().Be(ExitCode.Success);

        // Someone reads the table for a long time.
        await using var reader = await database.OpenConnectionAsync(token);
        await using var transaction = await reader.BeginTransactionAsync(token);
        await using (var command = new Npgsql.NpgsqlCommand("SELECT * FROM a", reader, transaction))
        {
            await command.ExecuteNonQueryAsync(token);
        }

        var (code, _, error) = Run("", "publish", "--source=p.pgpac", "--target", database.ConnectionString, "--lock-timeout=1");
        code.Should().Be(ExitCode.ToolFailure);
        error.Should().Contain("error PGDT4010: Rename the table public.a to public.b failed: canceling statement due to lock timeout. Nothing was changed.");

        await transaction.RollbackAsync(token);
        Run("", "publish", "--source=p.pgpac", "--target", database.ConnectionString).Code.Should().Be(ExitCode.DataLossBlocked);
    }

    private void WritePackage(string name, string[] schemas, string? before = null, string? after = null) => File.WriteAllBytes(Path.Combine(_directory, name), PackageWriter.Write(new()
    {
        Name = Path.GetFileNameWithoutExtension(name),
        Version = "1.2.0",
        PostgresVersion = 15,
        SearchPath = ["public"],
        Model = Model.Create(schemas.Select(schema => new ElementBuilder(SchemaKind.IdOf(schema)).Build()), []),
        PreDeploymentScripts = before is null ? [] : [new("before.sql", Encoding.UTF8.GetBytes(before))],
        PostDeploymentScripts = after is null ? [] : [new("after.sql", Encoding.UTF8.GetBytes(after))],
    }));

    private (ExitCode Code, string Output, string Error) Run(string input, params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = new CommandLineTool(output, error, new StringReader(input), _directory, _environment.GetValueOrDefault).Run(arguments, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
