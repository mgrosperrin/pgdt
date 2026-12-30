using System.Text.Json;

namespace PGDT.Cli.Tests;

public sealed class ImportCommandTests(PostgresFixture postgres) : IDisposable
{
    private const string Shop = """
        CREATE SCHEMA app;
        CREATE TYPE app.state AS ENUM ('open', 'paid');
        CREATE TABLE app.customers (id serial PRIMARY KEY, email text NOT NULL, "User" text);
        CREATE TABLE app.orders (id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, customer_id int NOT NULL REFERENCES app.customers, state app.state NOT NULL DEFAULT 'open');
        CREATE INDEX ON app.orders (customer_id);
        COMMENT ON TABLE app.orders IS 'What customers buy';
        CREATE VIEW app.open_orders AS SELECT o.id, c.email FROM app.orders o JOIN app.customers c ON c.id = o.customer_id WHERE o.state = 'open';
        """;

    private readonly string _directory = Directory.CreateTempSubdirectory("pgdt import é ").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory, PostgresVersionData, IntegrationTest]
    public async Task A_database_becomes_a_project(int version)
    {
        await using var database = await CreateAsync(version, Shop);

        var (code, output, error) = Run("import", "--connection", database.ConnectionString, "--output-directory", "Shop");

        (code, error).Should().Be((ExitCode.Success, ""));
        output.Should().Be("Written: Shop/Shop.pgproj, scripts: 5.\n");
        Files("Shop").Should().Equal("Shop.pgproj", "app/Enums/state.sql", "app/Tables/customers.sql", "app/Tables/orders.sql", "app/Views/open_orders.sql", "app/app.sql", "import-report.md");
        Read("Shop/app/Tables/customers.sql").Should().Contain("CREATE TABLE app.customers (").And.Contain("\"User\" text");
        Read("Shop/app/Tables/orders.sql").Should().Contain("COMMENT ON TABLE app.orders IS 'What customers buy';").And.Contain("CREATE INDEX ");
        Read("Shop/Shop.pgproj").Should().Contain($"<PostgresVersion>{version}</PostgresVersion>");
        Read("Shop/import-report.md").Should().Contain("Nothing is missing").And.NotContain("PGDT0");
    }

    [Theory, PostgresVersionData(Minimum = 18), IntegrationTest]
    public async Task What_a_project_cannot_have_is_in_the_report(int version)
    {
        await using var database = await CreateAsync(version, Shop + """
            CREATE OPERATOR app.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = int4eq);
            """);

        var (code, output, error) = Run("import", "--connection", database.ConnectionString, "--output-directory", "Shop", "--output", "json");

        code.Should().Be(ExitCode.Success);
        error.Should().Contain("warning PGDT0014: ");
        var result = JsonElement.Parse(output);
        result.GetProperty("project").GetString().Should().Be("Shop/Shop.pgproj");
        result.GetProperty("unsupported").EnumerateArray().Select(item => item.GetProperty("code").GetString()).Should().Equal("PGDT0014");
        Read("Shop/import-report.md").Should().Contain("- PGDT0014: ");
    }

    [Theory, PostgresVersionData(Minimum = 18), IntegrationTest]
    public async Task A_constraint_that_was_never_validated_is_named(int version)
    {
        await using var database = await CreateAsync(version, Shop + "ALTER TABLE app.customers ADD CONSTRAINT short CHECK (length(email) < 100) NOT VALID;");

        var (code, _, error) = Run("import", "--connection", database.ConnectionString, "--output-directory", "Shop");

        code.Should().Be(ExitCode.Success);
        error.Should().Contain("warning PGDT0032: The imported project does not say the same as the database about app.customers.short.").And.Subject.Split("PGDT0032").Should().HaveCount(2);
    }

    [Theory, PostgresVersionData(Minimum = 18), IntegrationTest]
    public async Task Options_choose_names_places_and_what_to_leave_out(int version)
    {
        await using var database = await CreateAsync(version, Shop + """
            CREATE SCHEMA other;
            CREATE TABLE other.t (id int);
            GRANT SELECT ON app.orders TO PUBLIC;
            """);
        string[] import = ["import", "--connection", database.ConnectionString, "--ignore-privileges", "--ignore-owner", "--exclude-schemas", "other", "--output-directory"];

        Run([.. import, "a", "--name", "Sales", "--layout", "by-kind"]).Should().Be((ExitCode.Success, "Written: a/Sales.pgproj, scripts: 5.\n", ""));
        Run([.. import, "b", "--layout", "by-schema"]).Code.Should().Be(ExitCode.Success);

        Files("a").Should().Equal("Enums/app.state.sql", "Sales.pgproj", "Schemas/app.sql", "Tables/app.customers.sql", "Tables/app.orders.sql", "Views/app.open_orders.sql", "import-report.md");
        Files("b").Should().Contain("app/orders.sql");
        Files("a").Concat(Files("b").Select(file => "../b/" + file)).Select(file => Read("a/" + file)).Should().NotContain(text => text.Contains("OWNER TO", StringComparison.Ordinal) || text.Contains("GRANT", StringComparison.Ordinal));
    }

    [Theory, PostgresVersionData(Minimum = 18), IntegrationTest]
    public async Task An_extension_that_PGDT_does_not_know_comes_with_its_pack(int version)
    {
        // From 18, a server also looks for extensions elsewhere.
        await using var database = await CreateAsync(version, """
            COPY (SELECT $$default_version = '1.0'$$) TO PROGRAM 'mkdir -p /tmp/pgdt/extension && cat > /tmp/pgdt/extension/pgdt_own.control';
            COPY (SELECT 'CREATE FUNCTION twice(int) RETURNS int LANGUAGE sql IMMUTABLE RETURN $1 * 2;') TO PROGRAM 'cat > /tmp/pgdt/extension/pgdt_own--1.0.sql';
            SET extension_control_path = '/tmp/pgdt:$system';
            CREATE EXTENSION pgdt_own SCHEMA public;
            CREATE VIEW public.v AS SELECT public.twice(2) AS four;
            """);

        var (code, _, error) = Run("import", "--connection", database.ConnectionString, "--output-directory", "Shop");

        (code, error).Should().Be((ExitCode.Success, ""));
        Files("Shop").Should().Contain("packs/pgdt_own.json");
        Read("Shop/Shop.pgproj").Should().Contain("<ExtensionReference Include=\"pgdt_own\" Pack=\"packs/pgdt_own.json\" />");
    }

    [Theory, UnitTest]
    [InlineData("--output-directory used", "PGDT0031")]
    [InlineData("--output-directory file.txt", "PGDT0031")]
    [InlineData("--output-directory x --layout flat", "PGDT0004")]
    [InlineData("--output-directory x --name a/b", "PGDT0004")]
    [InlineData("--output-directory x --name $(a)", "PGDT0004")]
    [InlineData("--output-directory x --ignore-owner=maybe", "PGDT0004")]
    [InlineData("--output-directory x --include-schemas ,", "PGDT0004")]
    [InlineData("--name x", "PGDT0004")]
    public void Nothing_is_written_when_something_is_wrong(string options, string expected)
    {
        Directory.CreateDirectory(Path.Combine(_directory, "used"));
        File.WriteAllText(Path.Combine(_directory, "used", "a.sql"), "");
        File.WriteAllText(Path.Combine(_directory, "file.txt"), "");

        // Nobody listens there: a connection would be another error.
        var (code, output, error) = Run([.. $"import --connection Host=127.0.0.1;Port=1 {options}".Split(' ')]);

        (code, output).Should().Be((ExitCode.ToolFailure, ""));
        error.Should().Contain($"error {expected}: ");
        Directory.Exists(Path.Combine(_directory, "x")).Should().BeFalse();
    }

    private async Task<PostgresDatabase> CreateAsync(int version, string sql)
    {
        var token = TestContext.Current.CancellationToken;
        var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync(sql, token);
        return database;
    }

    private IEnumerable<string> Files(string folder)
    {
        var root = Path.Combine(_directory, folder);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(root, file).Replace('\\', '/')).Order(StringComparer.Ordinal);
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(_directory, path));

    private (ExitCode Code, string Output, string Error) Run(params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = new CommandLineTool(output, error, TextReader.Null, _directory, _ => null).Run(arguments, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
