using PGDT.Core.Diagnostics;

namespace PGDT.Database.Tests;

[UnitTest]
public class DatabaseConnectionTests
{
    [Theory]
    [InlineData(null, "", "localhost:5432/postgres")]
    [InlineData("Host=db;Database=shop", "", "db:5432/shop")]
    [InlineData("Host=db;Username=me", "", "db:5432/me")]
    [InlineData(null, "PGHOST=server PGPORT=6000 PGDATABASE=shop PGUSER=me PGPASSWORD=secret PGSSLMODE=verify-full PGCONNECT_TIMEOUT=3", "server:6000/shop")]
    [InlineData("Host=db;Port=5433", "PGHOST=server PGPORT=6000 PGDATABASE=shop", "db:5433/shop")]
    public async Task What_the_connection_string_does_not_say_comes_from_the_environment(string? connectionString, string environment, string expected)
    {
        var variables = environment.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(item => item.Split('=')).ToDictionary(item => item[0], item => item[1]);
        var diagnostics = new DiagnosticBag();

        await using var connection = DatabaseConnection.Create(connectionString, null, variables.GetValueOrDefault, diagnostics);

        diagnostics.ToImmutable().Should().BeEmpty();
        connection!.Description.Should().Be(expected);
        connection.StatementTimeout.Should().Be(TimeSpan.FromMinutes(5));
    }

    [Theory]
    [InlineData(null, "", "server:5433/shop")]
    [InlineData("Host=db;Port=1", "PGPORT=6000 PGDATABASE=other", "db:1/shop")]
    [InlineData(null, "PGSERVICE=second", "db2:5432/second")]
    public async Task A_service_gives_what_the_connection_string_does_not_say(string? connectionString, string environment, string expected)
    {
        using var folder = new TemporaryFolder("""
            # The services of the team.

            [first]
            host=server
            port=5433
            dbname=shop
            user=me
            password=a=b
            sslmode=verify-full
            sslrootcert=system
            keepalives_idle=5

            [second]
            host=db2
            dbname=second
            """);
        var variables = new Dictionary<string, string> { ["PGSERVICE"] = "first", ["PGSERVICEFILE"] = folder.File };
        foreach (var item in environment.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(item => item.Split('=')))
        {
            variables[item[0]] = item[1];
        }

        var diagnostics = new DiagnosticBag();
        await using var connection = DatabaseConnection.Create(connectionString, null, variables.GetValueOrDefault, diagnostics);

        diagnostics.ToImmutable().Should().BeEmpty();
        connection!.Description.Should().Be(expected);
        connection.Explain(new IOException("a=b")).Should().Be(environment.Contains("second", StringComparison.Ordinal) ? "a=b" : "***");
    }

    [Theory]
    [InlineData("PGSERVICE=third", "No service file has it.")]
    [InlineData("PGSERVICE=wrong", "PGDT does not understand the line 2 of ")]
    [InlineData("PGSERVICE=unknown", "PGDT does not understand the line 4 of ")]
    [InlineData("PGSERVICE=wrong PGSERVICEFILE=/nothing/here", "The file /nothing/here cannot be read.")]
    public void A_service_that_cannot_be_used_is_an_error(string environment, string expected)
    {
        using var folder = new TemporaryFolder("[wrong]\nS3cret\n[unknown]\nS3cret=1\n");
        var variables = environment.Split(' ').Select(item => item.Split('=')).ToDictionary(item => item[0], item => item[1]);
        variables.TryAdd("PGSERVICEFILE", folder.File);
        var diagnostics = new DiagnosticBag();

        DatabaseConnection.Create("Host=db;Database=shop;Username=me", null, variables.GetValueOrDefault, diagnostics).Should().BeNull();

        var diagnostic = diagnostics.ToImmutable().Should().ContainSingle().Which;
        diagnostic.Code.Should().Be("PGDT0015");
        ProductAssemblies.Render(diagnostic.Message).Should().Contain(expected).And.NotContain("S3cret");
    }

    [Fact]
    public async Task The_service_files_of_the_user_and_of_the_machine_are_found()
    {
        using var folder = new TemporaryFolder("[machine]\nhost=a\ndbname=machine\n");
        var home = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(folder.File)!, "home", "postgresql")).Parent!.FullName;
        File.WriteAllText(OperatingSystem.IsWindows() ? Path.Combine(home, "postgresql", ".pg_service.conf") : Path.Combine(home, ".pg_service.conf"), "[mine]\nhost=b\ndbname=mine\n");

        (await DescribeAsync("mine")).Should().Be("b:5432/mine");
        (await DescribeAsync("machine")).Should().Be("a:5432/machine");

        async Task<string> DescribeAsync(string service)
        {
            await using var connection = DatabaseConnection.Create(null, null, name => name switch
            {
                "PGSERVICE" => service,
                "HOME" or "APPDATA" => home,
                "PGSYSCONFDIR" => Path.GetDirectoryName(folder.File),
                _ => null,
            }, new());
            return connection!.Description;
        }
    }

    [Theory]
    [InlineData("Host=db", "PGSSLROOTCERT=system", true)]
    [InlineData("Host=db;SSL Mode=VerifyFull", "PGSSLROOTCERT=system", true)]
    [InlineData("Host=db;Root Certificate=system", "PGSSLMODE=verify-full", true)]
    [InlineData("Host=db;SSL Mode=Prefer", "PGSSLROOTCERT=system", false)]
    [InlineData("Host=db", "PGSSLROOTCERT=system PGSSLMODE=require", false)]
    [InlineData("Host=db", "PGCHANNELBINDING=require PGSSLNEGOTIATION=postgres PGREQUIREAUTH=scram-sha-256,!md5", false)]
    [InlineData("Host=db", "PGCHANNELBINDING=require PGSSLNEGOTIATION=postgres PGREQUIREAUTH=scram-sha-256 PGTARGETSESSIONATTRS=any", true)]
    [InlineData("Host=db", "PGCHANNELBINDING=wrong", false)]
    public async Task What_makes_a_connection_safer_is_never_ignored(string connectionString, string environment, bool isAccepted)
    {
        var variables = environment.Split(' ').Select(item => item.Split('=')).ToDictionary(item => item[0], item => item[1]);
        var diagnostics = new DiagnosticBag();

        await using var connection = DatabaseConnection.Create(connectionString, null, variables.GetValueOrDefault, diagnostics);

        (connection is not null).Should().Be(isAccepted);
        diagnostics.ToImmutable().Select(diagnostic => diagnostic.Code).Should().Equal(isAccepted ? [] : ["PGDT0009"]);
    }

    [Theory]
    [InlineData("Host=db", true)]
    [InlineData("Host=db;SSL Mode=Require", true)]
    [InlineData("Host=db;SSL Mode=VerifyCA", true)]
    [InlineData("Host=db;SSL Mode=Prefer", false)]
    [InlineData("Host=db;SSL Mode=Allow", false)]
    [InlineData("Host=db;SSL Mode=Disable", false)]
    public async Task A_token_is_never_sent_in_clear(string connectionString, bool isAccepted)
    {
        var diagnostics = new DiagnosticBag();

        await using var connection = DatabaseConnection.Create(connectionString, "token", _ => null, diagnostics, isToken: true);

        (connection is not null).Should().Be(isAccepted);
        diagnostics.ToImmutable().Select(diagnostic => diagnostic.Code).Should().Equal(isAccepted ? [] : ["PGDT0027"]);
    }

    [Theory]
    [InlineData("Host=db;Password=S3cret;x")]
    [InlineData("postgresql://me:S3cret@db/shop")]
    [InlineData("Host=db;S3cret=1")]
    [InlineData("host=db port=1 user=me password=S3cret dbname=shop")]
    [InlineData("user=me password = S3cret")]
    [InlineData("dbname=shop password=S3cret")]
    [InlineData("Host=db;Port=S3cret")]
    [InlineData("Host=db;SSL Mode=S3cret")]
    [InlineData("Host=db;Command Timeout=-S3cret")]
    [InlineData("", "S3cret")]
    public void A_connection_string_that_cannot_be_read_is_not_repeated(string connectionString, string? port = null)
    {
        var diagnostics = new DiagnosticBag();

        DatabaseConnection.Create(connectionString, null, name => name == "PGPORT" ? port : null, diagnostics).Should().BeNull();

        var diagnostic = diagnostics.ToImmutable().Should().ContainSingle().Which;
        diagnostic.Code.Should().Be("PGDT0009");
        ProductAssemblies.Render(diagnostic.Message).Should().NotContain("S3cret");
    }

    private sealed class TemporaryFolder : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("pgdt service ").FullName;

        public TemporaryFolder(string text) => System.IO.File.WriteAllText(File, text);

        public string File => Path.Combine(_directory, "pg_service.conf");

        public void Dispose() => Directory.Delete(_directory, recursive: true);
    }
}
