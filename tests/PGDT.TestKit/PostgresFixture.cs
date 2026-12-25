using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using DotNet.Testcontainers.Builders;
using Testcontainers.PostgreSql;

namespace PGDT.TestKit;

/// <summary>
/// Gives tests a fresh database on a real PostgreSQL server of the version they ask for.
/// </summary>
/// <remarks>
/// Every <c>*.Tests</c> assembly has one instance (an xUnit assembly fixture), received through the constructor of
/// a test class. A server starts when a test first asks for its version, and is shared by the whole assembly.
/// </remarks>
public sealed class PostgresFixture : IAsyncDisposable
{
    /// <summary>
    /// Overrides the container image. <c>{version}</c> is replaced by the major version; the default is
    /// <c>postgres:{version}</c>.
    /// </summary>
    public const string ImageEnvironmentVariable = "PGDT_PG_IMAGE";

    /// <summary>
    /// Roles that every server has, for the scripts that name some. They cannot log in. A server has them for all its
    /// databases, so a test does not change them.
    /// </summary>
    public static ImmutableArray<string> Roles { get; } = ["app_owner", "app_reader", "app_writer", "Sales Team"];

    private readonly ConcurrentDictionary<int, Lazy<Task<PostgresServer>>> _servers = new();

    /// <summary>The shared server of a major version, started on first use.</summary>
    public async Task<PostgresServer> GetServerAsync(int majorVersion)
    {
        try
        {
            // Shared by all tests, so it must not depend on the cancellation token of the test that came first.
            return await _servers.GetOrAdd(majorVersion, version => new(() => StartAsync(version))).Value;
        }
        catch (DockerUnavailableException exception)
        {
            DockerRequirement.HandleMissingDocker(
                Environment.GetEnvironmentVariable(DockerRequirement.EnvironmentVariable), exception);
            throw;
        }
    }

    /// <summary>
    /// Creates a database that belongs to the calling test alone. Dispose it to drop it.
    /// </summary>
    /// <param name="majorVersion">The PostgreSQL major version.</param>
    /// <param name="template">The content to start from; an empty database when omitted.</param>
    /// <param name="cancellationToken">Cancels the creation.</param>
    public async Task<PostgresDatabase> CreateDatabaseAsync(
        int majorVersion, DatabaseTemplate? template = null, CancellationToken cancellationToken = default)
    {
        var server = await GetServerAsync(majorVersion);
        return await server.CreateDatabaseAsync(template, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (var server in _servers.Values.Where(server => server.IsValueCreated))
        {
            if (server.Value.IsCompletedSuccessfully)
            {
                await (await server.Value).DisposeAsync();
            }
        }
    }

    internal static string ImageFor(int majorVersion, string? imagePattern) =>
        (string.IsNullOrWhiteSpace(imagePattern) ? "postgres:{version}" : imagePattern)
        .Replace("{version}", majorVersion.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static async Task<PostgresServer> StartAsync(int majorVersion)
    {
        var image = ImageFor(majorVersion, Environment.GetEnvironmentVariable(ImageEnvironmentVariable));

        // The data is disposable: trade durability for speed.
        var container = new PostgreSqlBuilder(image)
            .WithCommand("-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off")
            .Build();

        try
        {
            await container.StartAsync();
        }
        catch
        {
            await container.DisposeAsync();
            throw;
        }

        await container.ExecScriptAsync(string.Concat(Roles.Select(role => $"CREATE ROLE \"{role}\"; ")));
        return new PostgresServer(majorVersion, container);
    }
}
