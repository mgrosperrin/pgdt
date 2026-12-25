using PGDT.Package;

namespace PGDT.Cli.Tests;

public sealed class ExtractCommandTests(PostgresFixture postgres) : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("pgdt cli é ").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task A_database_gives_a_package(int version)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync("CREATE SCHEMA app; COMMENT ON SCHEMA app IS 'é'; CREATE SCHEMA old; CREATE EXTENSION hstore SCHEMA app; CREATE CONVERSION app.t FOR 'LATIN1' TO 'UTF8' FROM iso8859_1_to_utf8", token);

        var (code, output, error) = Run("", _ => null, "extract", "--connection", database.ConnectionString, "--output-file", "out/Shop.pgpac", "--exclude-schemas", "old, public");

        (code, output).Should().Be((ExitCode.Success, ""));
        error.Should().Contain("pgdt: warning PGDT0014: ").And.Contain("app.t");
        var bytes = File.ReadAllBytes(Path.Combine(_directory, "out", "Shop.pgpac"));
        using var package = PackageReader.Open(new MemoryStream(bytes));
        (package.Manifest.Name, package.Manifest.PostgresVersion).Should().Be(("Shop", version));
        package.Manifest.ServerVersion.Should().StartWith($"{version}");
        package.ReadScripts().Should().BeEmpty();
        package.ReadModel().Elements.Select(element => element.Id.ToString()).Should().Equal("extension:hstore", "extension:plpgsql", "schema:app");
        package.ReadReferences().Should().ContainSingle().Which.Name.Should().Be("hstore");

        // The same state gives the same bytes. The password can come from elsewhere.
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(database.ConnectionString);
        var password = builder.Password!;
        builder.Password = null;
        Run(password + "\n", _ => null, "extract", $"--connection={builder}", "--password-stdin", "--output-file=Shop.pgpac", "--include-schemas", "app").Code.Should().Be(ExitCode.Success);
        File.ReadAllBytes(Path.Combine(_directory, "Shop.pgpac")).Should().Equal(bytes);
        Run("", name => name == "PGPASSWORD" ? password : null, "extract", $"--connection={builder}", "--output-file=Shop.pgpac").Code.Should().Be(ExitCode.Success);

        (code, _, error) = Run("wrong\n", _ => null, "extract", $"--connection={builder}", "--password-stdin", "--output-file=new.pgpac");
        code.Should().Be(ExitCode.ToolFailure);
        error.Should().Contain("error PGDT0010: ").And.NotContain("wrong");
        File.Exists(Path.Combine(_directory, "new.pgpac")).Should().BeFalse();
    }

    [Fact, UnitTest]
    public void The_command_explains_itself()
    {
        Run("", _ => null, "extract", "--help").Output.Should().ContainAll("Usage: pgdt extract --output-file <path>", "--connection <string>", "--password-stdin", "--include-schemas <a,b>", "--exclude-schemas <a,b>", "--locale <tag>");
        Run("", _ => null, "extract").Error.Should().Contain("error PGDT0004: ").And.Contain("--output-file is missing.");
        Run("", _ => null, "extract", "--output-file", "a", "--connection", "x").Error.Should().Contain("error PGDT0009: ");
    }

    [Theory, UnitTest]
    [InlineData("A value does not follow an option.", "extract", "--output-file", "x", "--connection", "Host=h;", "Password=S3cret")]
    [InlineData("--conection is not an option of this command.", "extract", "--output-file", "x", "--conection=Host=h;Password=S3cret")]
    [InlineData("--password-stdin takes no value.", "extract", "--output-file", "x", "--password-stdin=S3cret")]
    [InlineData("--include-schemas is there twice.", "extract", "--output-file", "x", "--include-schemas", "a", "--include-schemas", "b")]
    [InlineData("--include-schemas cannot be ,.", "extract", "--output-file", "x", "--include-schemas", ",")]
    [InlineData("A value does not follow an option.", "Host=h;Password=S3cret")]
    public void Wrong_arguments_are_explained_without_a_secret(string message, params string[] arguments)
    {
        var (code, _, error) = Run("", _ => null, arguments);

        code.Should().Be(ExitCode.ToolFailure);
        error.Should().Contain("PGDT0004").And.Contain(message).And.NotContain("S3cret");
    }

    private (ExitCode Code, string Output, string Error) Run(string input, Func<string, string?> environment, params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = new CommandLineTool(output, error, new StringReader(input), _directory, environment).Run(arguments, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
