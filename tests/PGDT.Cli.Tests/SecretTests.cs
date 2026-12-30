using System.Text;

namespace PGDT.Cli.Tests;

/// <summary>
/// No password is in what the tool says or writes, whether it succeeds or not (rule C10). Neither is the value of a variable,
/// except in a script that someone asks for.
/// </summary>
public sealed class SecretTests(PostgresFixture postgres) : IDisposable
{
    private const string Password = "S3cr3t-of-the-role";
    private const string Value = "S3cr3t-of-the-variable";

    private readonly string _directory = Directory.CreateTempSubdirectory("pgdt secrets ").FullName;
    private readonly StringBuilder _said = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task Nothing_shows_a_secret(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        await using var empty = await postgres.CreateDatabaseAsync(version, cancellationToken: Token);
        var role = $"{database.Name}_secret";
        await database.ExecuteAsync($"CREATE ROLE {role} SUPERUSER LOGIN PASSWORD '{Password}'; CREATE SCHEMA app; CREATE TABLE app.t (id integer PRIMARY KEY, name text)", Token);
        try
        {
            var (source, target) = (As(database.ConnectionString, role, null), As(empty.ConnectionString, role, null));
            var (withSource, withTarget) = (As(source, role, Password), As(target, role, Password));
            File.WriteAllText(Path.Combine(_directory, "after.sql"), "DO $$ BEGIN RAISE NOTICE '${Key}'; RAISE EXCEPTION 'no ${Key}'; END $$");
            File.WriteAllText(Path.Combine(_directory, "schema.sql"), "CREATE SCHEMA app; CREATE TABLE app.t (id integer PRIMARY KEY, other text);");
            File.WriteAllText(Path.Combine(_directory, "project.json"), """
                { "schemaVersion": 1, "projectDirectory": ".", "output": "shop.pgpac", "name": "Shop", "version": "1.0.0",
                  "items": [ { "kind": "build", "path": "schema.sql" }, { "kind": "postDeploy", "path": "after.sql" } ] }
                """);
            Run("compile", "--manifest", "project.json").Should().Be(ExitCode.Success, _said.ToString());

            // From the connection string, the standard input and the environment.
            foreach (var (one, other, input, environment) in new[] { (withSource, withTarget, "", null), (source, target, $"{Password}\n{Password}\n", null), (source, target, "", Password) })
            {
                string[] typed = input.Length > 0 ? ["--password-stdin"] : [];
                var folder = $"Project{_said.Length}";
                RunWith("extract", "--connection", one, "--output-file=db.pgpac").Should().Be(ExitCode.Success, _said.ToString());
                RunWith("import", "--connection", one, "--output-directory", folder).Should().Be(ExitCode.Success, _said.ToString());
                RunWith("compare", "--source", one, "--target", other, "--output=json").Should().Be(ExitCode.Success, _said.ToString());
                foreach (var format in new[] { "text", "json", "markdown" })
                {
                    RunWith("report", "--source=shop.pgpac", "--target", other, "--var", $"Key={Value}", $"--output={format}", $"--output-file=report.{format}").Should().Be(ExitCode.Success, _said.ToString());
                }

                RunWith("script", "--source=shop.pgpac", "--target", other, "--var", "Key=x", "--output-file=deploy.sql").Should().Be(ExitCode.Success, _said.ToString());
                File.WriteAllText(Path.Combine(_directory, $"{folder}.sql"), "CREATE SCHEMA app;");
                File.WriteAllText(Path.Combine(_directory, $"{folder}.json"), $$"""
                    { "schemaVersion": 1, "projectDirectory": ".", "output": "old.pgpac", "name": "Old", "version": "1.0.0", "items": [ { "kind": "build", "path": "{{folder}}.sql" } ] }
                    """);
                RunWith("update-project", $"--project={folder}.json", "--source", one, "--ignore-owner", "--ignore-privileges", "--yes").Should().Be(ExitCode.Success, _said.ToString());

                // The server repeats the variable in its error, at the last step.
                var before = _said.Length;
                RunWith("publish", "--source=shop.pgpac", "--target", other, "--var", $"Key={Value}", "--dry-run").Should().Be(ExitCode.ToolFailure);
                _said.ToString(before, _said.Length - before).Should().Contain("PGDT4010").And.Contain("no ***");
                RunWith("publish", "--source=shop.pgpac", "--target", other, "--var", $"Key={Value}", "--output=json").Should().Be(ExitCode.ToolFailure);

                ExitCode RunWith(string command, params string[] arguments) => RunAll(input, environment, [command, .. arguments, .. typed]);
            }

            // Mistakes, where a tool repeats what it received.
            Run("compare", "--source=shop.pgpac", "--target", $"Host=127.0.0.1;Port=1;Timeout=2;Username={role};Password={Password}").Should().Be(ExitCode.ToolFailure);
            Run("compare", "--source=shop.pgpac", "--target", $"Hots=127.0.0.1;Password={Password}").Should().Be(ExitCode.ToolFailure);
            Run("compare", "--source=shop.pgpac", "--target", $"Password={Password}", "Extra=1").Should().Be(ExitCode.ToolFailure);
            Run("compare", $"Host=x;Password={Password}").Should().Be(ExitCode.ToolFailure);
            Run("compare", "--source", $"postgresql://{role}:{Password}@127.0.0.1:1/x", "--target=shop.pgpac").Should().Be(ExitCode.ToolFailure);
            Run("publish", "--source=shop.pgpac", "--target", withTarget, "--var", Value).Should().Be(ExitCode.ToolFailure);
            Run("publish", "--source=shop.pgpac", "--target", withTarget, "--var", $"a b={Value}").Should().Be(ExitCode.ToolFailure);
            await database.ExecuteAsync($"ALTER ROLE {role} PASSWORD 'another'", Token);
            Run("extract", "--connection", withSource, "--output-file=never.pgpac").Should().Be(ExitCode.ToolFailure);

            _said.Length.Should().BeGreaterThan(2_000);
            _said.ToString().Should().NotContain("S3cr3t");
            foreach (var file in Directory.GetFiles(_directory, "*", SearchOption.AllDirectories))
            {
                ContentOf(file).Should().NotContain("S3cr3t", file);
            }
        }
        finally
        {
            await database.ExecuteAsync($"DROP ROLE {role}", Token);
        }

        ExitCode Run(params string[] arguments) => RunAll("", null, arguments);
    }

    private ExitCode RunAll(string input, string? password, string[] arguments)
    {
        using var writer = new StringWriter(_said);
        return new CommandLineTool(writer, writer, new StringReader(input), _directory, name => name == "PGPASSWORD" ? password : null).Run(arguments, Token);
    }

    private static string As(string connectionString, string role, string? password)
    {
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(connectionString) { Username = role, Pooling = false };
        if (password is null)
        {
            builder.Remove("Password");
        }
        else
        {
            builder.Password = password;
        }

        return builder.ConnectionString;
    }

    /// <summary>A Package is an archive, whose content is compressed.</summary>
    private static string ContentOf(string path)
    {
        if (!path.EndsWith(".pgpac", StringComparison.Ordinal))
        {
            return File.ReadAllText(path);
        }

        using var archive = System.IO.Compression.ZipFile.OpenRead(path);
        return string.Concat(archive.Entries.Select(entry =>
        {
            using var reader = new StreamReader(entry.Open());
            return entry.FullName + reader.ReadToEnd();
        }));
    }
}
