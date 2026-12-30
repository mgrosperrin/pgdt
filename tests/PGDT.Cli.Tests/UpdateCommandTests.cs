using System.Text;
using System.Text.Json;

namespace PGDT.Cli.Tests;

public sealed class UpdateCommandTests(PostgresFixture postgres) : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("pgdt update é ").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task Scripts_follow_a_database(int version)
    {
        var token = TestContext.Current.CancellationToken;
        WriteProject(version, ("tables.sql", "-- Ours.\nCREATE TABLE a (id int);\n\nCREATE TABLE gone (id int);\n"), ("old.sql", "CREATE TABLE old (id int);\n"));
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync("CREATE TABLE a (id int, name text); CREATE SCHEMA app; CREATE TABLE app.new (id int)", token);
        string[] update = ["update-project", "--project", "project.json", "--source", database.ConnectionString, "--ignore-owner", "--ignore-privileges"];

        var (code, output, error) = Run("", [.. update, "--dry-run"]);
        (code, error).Should().Be((ExitCode.Success, ""));
        output.Should().Be("app/Tables/new.sql: new.\napp/app.sql: new.\nold.sql: deleted, because nothing is left in it.\ntables.sql: changed.\n");
        Files().Should().Equal("old.sql", "project.json", "tables.sql");

        // No answer, then no.
        Run("", update).Code.Should().Be(ExitCode.ToolFailure);
        (code, output, _) = Run("n\n", update);
        code.Should().Be(ExitCode.Success);
        output.Should().EndWith("Files to change: 4. Type y for yes.\nNothing was changed.\n");
        Files().Should().Equal("old.sql", "project.json", "tables.sql");

        // This manifest is a list that nobody makes again.
        (code, _, error) = Run("y\n", update);
        code.Should().Be(ExitCode.Success);
        error.Should().Be("pgdt: warning PGDT0035: The project does not have the new file app/Tables/new.sql. Add it to the project file.\npgdt: warning PGDT0035: The project does not have the new file app/app.sql. Add it to the project file.\n");
        Files().Should().Equal("app/Tables/new.sql", "app/app.sql", "project.json", "tables.sql");
        Read("tables.sql").Should().Be("-- Ours.\nCREATE TABLE public.a (\n    id integer,\n    name text\n);\n");
        Read("app/app.sql").Should().Be("CREATE SCHEMA app;\n");

        WriteManifest(version);
        Run("", update).Should().Be((ExitCode.Success, "The scripts already say the same: nothing to change.\n", ""));
    }

    [Fact, UnitTest]
    public void Only_the_chosen_differences_change_the_scripts()
    {
        WriteProject(17, ("wanted.sql", "CREATE TABLE a (id bigint); CREATE TABLE b (id bigint);"));
        Run("", "compile", "--manifest", "project.json").Code.Should().Be(ExitCode.Success);
        File.Delete(Path.Combine(_directory, "wanted.sql"));
        File.Move(Path.Combine(_directory, "out.pgpac"), Path.Combine(_directory, "wanted.pgpac"));
        WriteProject(17, ("t.sql", "\uFEFFCREATE TABLE a (id int);\r\nCREATE TABLE b (id int);\r\n"));
        Run("", "compile", "--manifest", "project.json").Code.Should().Be(ExitCode.Success);
        var ids = JsonElement.Parse(Run("", "compare", "--source", "wanted.pgpac", "--target", "out.pgpac", "--output", "json").Output).GetProperty("differences").EnumerateArray()
            .ToDictionary(item => item.GetProperty("element").GetString()!, item => item.GetProperty("id").GetString()!);

        var (code, output, _) = Run("", "update-project", "--project", "project.json", "--source", "wanted.pgpac", "--include", ids["table:public.b"], "--yes", "--output", "json");

        code.Should().Be(ExitCode.Success);
        var result = JsonElement.Parse(output);
        result.GetProperty("applied").GetBoolean().Should().BeTrue();
        result.GetProperty("files").EnumerateArray().Select(file => $"{file.GetProperty("change").GetString()} {file.GetProperty("path").GetString()}").Should().Equal("alter t.sql");
        File.ReadAllBytes(Path.Combine(_directory, "t.sql")).Should().Equal(Encoding.UTF8.GetBytes("\uFEFFCREATE TABLE a (id int);\r\nCREATE TABLE public.b (\r\n    id bigint\r\n);\r\n"));

        Run("", "update-project", "--project", "project.json", "--source", "wanted.pgpac", "--include", "nothing", "--yes").Error.Should().Contain("error PGDT5006: ");
    }

    [Fact, UnitTest]
    public void Nothing_changes_when_the_project_has_or_would_have_errors()
    {
        WriteProject(17, ("wanted.sql", "CREATE TABLE p (a int) PARTITION BY RANGE (a); CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (5); CREATE TABLE p2 PARTITION OF p FOR VALUES FROM (5) TO (10);"));
        Run("", "compile", "--manifest", "project.json").Code.Should().Be(ExitCode.Success);
        File.Move(Path.Combine(_directory, "out.pgpac"), Path.Combine(_directory, "wanted.pgpac"));
        File.Delete(Path.Combine(_directory, "wanted.sql"));
        const string Text = "CREATE TABLE p (a int) PARTITION BY RANGE (a); CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (10);";
        WriteProject(17, ("t.sql", Text));

        var (_, output, _) = Run("", "update-project", "--project", "project.json", "--source", "wanted.pgpac", "--dry-run", "--output", "json", "--exclude", "nothing");
        output.Should().Contain("PGDT5006");
        Run("", "compile", "--manifest", "project.json").Code.Should().Be(ExitCode.Success);
        var id = JsonElement.Parse(Run("", "compare", "--source", "wanted.pgpac", "--target", "out.pgpac", "--output", "json").Output).GetProperty("differences").EnumerateArray()
            .Single(item => item.GetProperty("element").GetString() == "table:public.p2").GetProperty("id").GetString()!;
        (var code, output, var error) = Run("", "update-project", "--project", "project.json", "--source", "wanted.pgpac", "--include", id, "--yes");
        (code, output).Should().Be((ExitCode.ProjectErrors, ""));
        error.Should().Contain("error PGDT0033: ");
        Read("t.sql").Should().Be(Text);

        File.WriteAllText(Path.Combine(_directory, "t.sql"), "CREATE TABL p;");
        (code, _, error) = Run("", "update-project", "--project", "project.json", "--source", "wanted.pgpac", "--yes");
        code.Should().Be(ExitCode.ProjectErrors);
        error.Should().Contain("t.sql(1,8): error PGDT1001: ");
    }

    private void WriteProject(int version, params (string Path, string Text)[] files)
    {
        foreach (var (path, text) in files)
        {
            File.WriteAllText(Path.Combine(_directory, path), text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        WriteManifest(version);
    }

    /// <summary>With all the scripts that are there, as a build does.</summary>
    private void WriteManifest(int version) => File.WriteAllText(Path.Combine(_directory, "project.json"), JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        output = "out.pgpac",
        properties = new { postgresVersion = version },
        items = Files().Where(file => file.EndsWith(".sql", StringComparison.Ordinal)).Select(file => new { kind = "build", path = file }),
    }));

    private IEnumerable<string> Files() =>
        Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(_directory, file).Replace('\\', '/')).Order(StringComparer.Ordinal);

    private string Read(string path) => File.ReadAllText(Path.Combine(_directory, path));

    private (ExitCode Code, string Output, string Error) Run(string input, params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = new CommandLineTool(output, error, new StringReader(input), _directory, _ => null).Run(arguments, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
