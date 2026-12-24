using Npgsql;

namespace PGDT.TestKit;

/// <summary>A database that belongs to one test. Disposing it drops it, even if connections are still open.</summary>
public sealed class PostgresDatabase : IAsyncDisposable
{
    private readonly PostgresServer _server;

    internal PostgresDatabase(PostgresServer server, string name)
    {
        _server = server;
        Name = name;
        ConnectionString = server.ConnectionStringFor(name);
    }

    /// <summary>The database name; safe to use unquoted.</summary>
    public string Name { get; }

    /// <summary>The PostgreSQL major version of the server.</summary>
    public int MajorVersion => _server.MajorVersion;

    /// <summary>A superuser connection string.</summary>
    public string ConnectionString { get; }

    /// <summary>Opens a new connection, which the caller disposes.</summary>
    public async Task<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs a script, which may hold several statements, on its own connection.</summary>
    public Task ExecuteAsync(string sql, CancellationToken cancellationToken = default) =>
        PostgresServer.ExecuteAsync(ConnectionString, sql, cancellationToken);

    /// <summary>Runs a query and returns the first column of its first row.</summary>
    public async Task<T?> ScalarAsync<T>(string sql, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(cancellationToken) is T value ? value : default;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => new(_server.DropDatabaseAsync(Name));
}
