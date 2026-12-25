using System.Text.Json;
using System.Text.Json.Nodes;
using PGDT.Core.Modeling;
using PGDT.Elements.Schemas;
using PGDT.Package;

namespace PGDT.Cli.Tests;

public sealed class CompareCommandTests(PostgresFixture postgres) : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("pgdt cli é ").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact, UnitTest]
    public void Two_packages_are_compared()
    {
        WritePackage("Shop.pgpac", "app", "new");
        WritePackage("Old.pgpac", "app", "old");

        var (code, output, error) = Run("", "compare", "--source", "Shop.pgpac", "--target", "Old.pgpac");

        (code, error).Should().Be((ExitCode.Success, ""));
        output.ReplaceLineEndings("\n").Should().Be("""
            Source: Shop 1.2.0, package for PostgreSQL 18
            Target: Old 1.2.0, package for PostgreSQL 18

            Differences: 2. To create: 1. To change: 0. To rename: 0. Only in the target: 1.

            Differences
              + The schema new is missing from the target.
              - The schema old is only in the target.

            """.ReplaceLineEndings("\n"));

        // Every option of the comparison, in two languages, in a file.
        (code, output, _) = Run("", "compare", "--source=Shop.pgpac", "--target=Old.pgpac", "--fail-on-diff", "--exclude-schemas", "old", "--ignore-comments", "--output=markdown", "--output-file=out/report.md", "--locale=qps-ploc");
        (code, output).Should().Be((ExitCode.DifferencesFound, ""));
        File.ReadAllText(Path.Combine(_directory, "out", "report.md")).Should().StartWith("# \\[").And.Contain("new").And.NotContain(" old ");
        Run("", "compare", "--source=Shop.pgpac", "--target=Old.pgpac", "--fail-on-diff", "--exclude-object-types", "schema,extension").Code.Should().Be(ExitCode.Success);

        // An editor shows both sides.
        (_, output, _) = Run("", "compare", "--source=Shop.pgpac", "--target=Old.pgpac", "--with-scripts", "--output=json");
        JsonNode.Parse(output)!["differences"]!.AsArray().Select(difference => $"{difference!["element"]} {difference["scripts"]!.ToJsonString()}").Should().Equal(
            """schema:new {"before":null,"after":"CREATE SCHEMA new;\n"}""",
            """schema:old {"before":"CREATE SCHEMA old;\n","after":null}""");
    }

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task A_side_can_be_a_database(int version)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await using var other = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync("CREATE SCHEMA app; COMMENT ON SCHEMA app IS 'é'", token);
        await other.ExecuteAsync("CREATE SCHEMA app; CREATE SCHEMA more", token);
        WritePackage("Shop.pgpac", "app");

        var (code, output, _) = Run("", "compare", "--source=Shop.pgpac", "--target", database.ConnectionString, "--output=json", "--fail-on-diff");
        code.Should().Be(ExitCode.DifferencesFound);
        var json = JsonElement.Parse(output);
        json.GetProperty("target").GetProperty("type").GetString().Should().Be("database");
        json.GetProperty("target").GetProperty("postgresVersion").GetInt32().Should().Be(version);
        json.GetProperty("differences").EnumerateArray().Should().ContainSingle().Which.GetProperty("properties")[0].GetProperty("before").GetProperty("text").GetString().Should().Be("é");

        // The password of each database, and none of them in a text.
        var (source, password) = WithoutPassword(database.ConnectionString);
        (code, output, var error) = Run($"{password}\n{password}\n", "compare", "--source", source, "--target", WithoutPassword(other.ConnectionString).Text, "--password-stdin");
        code.Should().Be(ExitCode.Success, error);
        output.Should().Contain("~ The schema app is different.").And.Contain("- The schema more is only in the target.").And.NotContain(password);
        Run($"{password}\n", "compare", "--source", "Shop.pgpac", "--target", source, "--password-stdin", "--ignore-comments", "--fail-on-diff").Code.Should().Be(ExitCode.Success);
        Run("", "compare", "--source", database.ConnectionString, "--target", database.ConnectionString, "--fail-on-diff").Code.Should().Be(ExitCode.Success);
    }

    [Theory, UnitTest]
    [InlineData("nothere.pgpac", "error PGDT0016: ", "There is no such file")]
    [InlineData("broken.pgpac", "error PGDT0016: ", "damaged")]
    [InlineData("postgres://me:secret@host/db", "error PGDT0009: ", "connection string")]
    [InlineData("Hots=me;Password=secret", "error PGDT0009: ", "connection string")]
    public void A_side_that_cannot_be_used_is_an_error(string side, string code, string reason)
    {
        WritePackage("Shop.pgpac", "app");
        File.WriteAllText(Path.Combine(_directory, "broken.pgpac"), "x");

        foreach (var arguments in new[] { new[] { side, "Shop.pgpac" }, ["Shop.pgpac", side] })
        {
            var result = Run("", "compare", "--source", arguments[0], "--target", arguments[1]);
            (result.Code, result.Output).Should().Be((ExitCode.ToolFailure, ""));
            result.Error.Should().Contain(code).And.Contain(reason).And.NotContain("secret");
        }
    }

    [Theory, UnitTest]
    [InlineData("--output=xml", "--output cannot be xml")]
    [InlineData("--exclude-object-types=schema,tabel", "--exclude-object-types cannot be tabel")]
    [InlineData("--ignore-comments=maybe", "--ignore-comments cannot be maybe")]
    public void A_wrong_option_is_an_error(string option, string message)
    {
        var (code, _, error) = Run("", "compare", "--source=a", "--target=b", option);

        code.Should().Be(ExitCode.ToolFailure);
        error.Should().Contain("error PGDT0004: ").And.Contain(message);
    }

    private static (string Text, string Password) WithoutPassword(string connectionString)
    {
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(connectionString);
        var password = builder.Password!;
        builder.Password = null;
        return (builder.ToString(), password);
    }

    private void WritePackage(string name, params string[] schemas) => File.WriteAllBytes(Path.Combine(_directory, name), PackageWriter.Write(new()
    {
        Name = Path.GetFileNameWithoutExtension(name),
        Version = "1.2.0",
        PostgresVersion = 18,
        SearchPath = ["public"],
        Model = Model.Create(schemas.Select(schema => new ElementBuilder(SchemaKind.IdOf(schema)).Build()), []),
    }));

    private (ExitCode Code, string Output, string Error) Run(string input, params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = new CommandLineTool(output, error, new StringReader(input), _directory, _ => null).Run(arguments, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
