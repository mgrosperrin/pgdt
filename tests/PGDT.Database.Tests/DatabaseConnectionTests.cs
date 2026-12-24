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
    [InlineData("Host=db;Database=shop")]
    [InlineData("Host=db;Username=me")]
    [InlineData("Database=shop;Username=me")]
    public void A_service_file_is_not_ignored_silently(string connectionString)
    {
        var diagnostics = new DiagnosticBag();

        DatabaseConnection.Create(connectionString, null, name => name == "PGSERVICE" ? "shop" : null, diagnostics).Should().BeNull();
        diagnostics.ToImmutable().Should().ContainSingle().Which.Code.Should().Be("PGDT0015");
        DatabaseConnection.Create("Host=db;Database=shop;Username=me", null, name => name == "PGSERVICE" ? "shop" : null, diagnostics).Should().NotBeNull();
        DatabaseConnection.Create(null, null, name => name is "PGSERVICE" or "PGHOST" or "PGDATABASE" or "PGUSER" ? "shop" : null, diagnostics).Should().NotBeNull();
    }

    [Theory]
    [InlineData("Host=db;Password=S3cret;x")]
    [InlineData("postgresql://me:S3cret@db/shop")]
    [InlineData("Host=db;S3cret=1")]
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
}
