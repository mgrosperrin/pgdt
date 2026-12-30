using System.Text.RegularExpressions;
using PGDT.Core.Messages;

namespace PGDT.Cli.Tests;

/// <summary>Everything that people read comes from the catalogs of messages: in the pseudo-locale, it is between brackets.</summary>
public sealed partial class LocalizationTests(PostgresFixture postgres) : IDisposable
{
    private const string Database = """
        CREATE SCHEMA app;
        CREATE TYPE app.state AS ENUM ('open', 'paid');
        CREATE TABLE app.customers (id integer PRIMARY KEY, email varchar(100) NOT NULL, old text);
        CREATE TABLE app.orders (id bigint PRIMARY KEY, customer_id integer REFERENCES app.customers, state app.state DEFAULT 'open');
        CREATE INDEX orders_customer ON app.orders (customer_id);
        CREATE VIEW app.open_orders AS SELECT o.id, c.email FROM app.orders o JOIN app.customers c ON c.id = o.customer_id;
        CREATE FUNCTION app.total() RETURNS bigint LANGUAGE sql AS 'SELECT count(*) FROM app.orders';
        INSERT INTO app.customers VALUES (1, 'a@example.com', 'x');
        """;

    private readonly string _directory = Directory.CreateTempSubdirectory("pgdt words ").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory, PostgresVersionData(Minimum = 18), IntegrationTest]
    public async Task Every_line_that_people_read_can_be_translated(int version)
    {
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await database.ExecuteAsync(Database, TestContext.Current.CancellationToken);
        await using var empty = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        var (source, target) = (database.ConnectionString, empty.ConnectionString);
        var (project, count) = (Path.Combine(_directory, "Shop"), 0);

        Read("import", "--connection", source, "--output-directory", "Shop");
        Lines(File.ReadAllText(Path.Combine(project, "import-report.md"))).Should().BeEmpty();
        Read("extract", "--connection", source, "--output-file", "shop.pgpac");
        Read("compare", "--source=shop.pgpac", "--target", target);
        Read("compare", "--source=shop.pgpac", "--target", target, "--output=markdown");
        Read("report", "--source=shop.pgpac", "--target", target);
        Read("script", "--source=shop.pgpac", "--target", target, "--output-file=deploy.sql");
        Read("publish", "--source=shop.pgpac", "--target", target, "--dry-run");
        Read("publish", "--source=shop.pgpac", "--target", target).Should().Be(ExitCode.Success);
        Read("publish", "--source=shop.pgpac", "--target", target).Should().Be(ExitCode.Success);

        // What is not usual: other properties, data that would be lost, wrong arguments, files and scripts.
        await database.ExecuteAsync("""
            DROP VIEW app.open_orders; CREATE VIEW app.open_orders AS SELECT id FROM app.orders;
            ALTER TABLE app.customers ALTER email TYPE varchar(20), DROP old, ADD birth date;
            ALTER TABLE app.orders ADD CHECK (id > 0) NOT VALID, OWNER TO app_owner;
            COMMENT ON TABLE app.orders IS 'Orders'; ALTER TYPE app.state ADD VALUE 'closed' BEFORE 'paid';
            """, TestContext.Current.CancellationToken);
        await empty.ExecuteAsync("INSERT INTO app.customers VALUES (1, 'someone-with-a-long-name@example.com', 'x'); CREATE TABLE app.more ()", TestContext.Current.CancellationToken);
        File.WriteAllText(Path.Combine(_directory, "old.sql"), "CREATE SCHEMA app; CREATE TABLE app.gone (id int);");
        File.WriteAllText(Path.Combine(_directory, "old.json"), """
            { "schemaVersion": 1, "projectDirectory": ".", "output": "old.pgpac", "name": "Old", "version": "1.0.0", "items": [ { "kind": "build", "path": "old.sql" } ] }
            """);
        Read("update-project", "--project=old.json", "--source", source, "--yes").Should().Be(ExitCode.ProjectErrors);
        Read("update-project", "--project=old.json", "--source", source, "--ignore-owner", "--ignore-privileges", "--yes").Should().Be(ExitCode.Success);
        Read("import", "--connection", source, "--output-directory", "Again");
        Read("extract", "--connection", source, "--output-file", "new.pgpac");
        Read("compare", "--source=new.pgpac", "--target", target);
        Read("report", "--source=new.pgpac", "--target", target, "--drop-objects-not-in-source");
        Read("publish", "--source=new.pgpac", "--target", target);
        Read("publish", "--source=new.pgpac", "--target", target, "--drop-objects-not-in-source", "--block-on-possible-data-loss=false", "--dry-run");
        Read("publish", "--source=missing.pgpac", "--target", target);
        Read("publish", "--source=new.pgpac", "--target", target, "--transaction-mode=both");
        Read("compare", "--source=new.pgpac", "--target=Host=127.0.0.1;Port=1;Timeout=2");
        Read("nothing");
        count.Should().BeGreaterThan(100);

        ExitCode Read(params string[] arguments)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = new CommandLineTool(output, error, new StringReader(""), _directory, name => name == "PGDT_UI_LANGUAGE" ? PseudoLocale.Culture.Name : null).Run(arguments, TestContext.Current.CancellationToken);
            Lines(output + "\n" + error).Should().BeEmpty("{0} says it", string.Join(' ', arguments));
            count += Message().Count(output + "\n" + error);
            TestContext.Current.TestOutputHelper!.WriteLine($"{string.Join(' ', arguments)}: {code}\n{output}{error}");
            return code;
        }
    }

    /// <summary>The lines with a word that is neither in a message nor something that nobody translates.</summary>
    private static IEnumerable<string> Lines(string text)
    {
        // A message can have others in it.
        for (var before = ""; before != text;)
        {
            (before, text) = (text, Message().Replace(text, ""));
        }

        return text.Split('\n').Where(line => Word().IsMatch(Known().Replace(line, "")));
    }

    [GeneratedRegex(@"\[[^\[\]]*\]")]
    private static partial Regex Message();

    /// <summary>The start of a problem, as MSBuild reads it, and the id of a difference.</summary>
    [GeneratedRegex(@"^(.*: |)(error|warning|info) PGDT\d{4}: |PGDT\d{4}|\b[0-9a-f]{16}\b")]
    private static partial Regex Known();

    [GeneratedRegex(@"\p{L}{2}")]
    private static partial Regex Word();
}
