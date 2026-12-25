using System.Collections.Concurrent;
using System.Globalization;
using Npgsql;
using PGDT.Parsing;
using PGDT.Text;
using Testcontainers.PostgreSql;

namespace PGDT.TestKit;

/// <summary>A running PostgreSQL container.</summary>
public sealed class PostgresServer : IAsyncDisposable
{
    private readonly PostgreSqlContainer _container;
    private readonly ConcurrentDictionary<DatabaseTemplate, Lazy<Task<string>>> _templates = new();
    private int _databaseCount;

    internal PostgresServer(int majorVersion, PostgreSqlContainer container)
    {
        MajorVersion = majorVersion;
        _container = container;
    }

    /// <summary>The PostgreSQL major version.</summary>
    public int MajorVersion { get; }

    internal async Task<PostgresDatabase> CreateDatabaseAsync(
        DatabaseTemplate? template, CancellationToken cancellationToken)
    {
        // The template is shared by all tests, so building it ignores the token of the test that came first.
        var source = template is null
            ? "template0"
            : await _templates.GetOrAdd(template, key => new(() => BuildTemplateAsync(key))).Value;

        var name = NextName("test");
        await ExecuteOnServerAsync($"CREATE DATABASE {name} TEMPLATE {source}", cancellationToken);
        return new PostgresDatabase(this, name);
    }

    internal Task DropDatabaseAsync(string name) =>
        ExecuteOnServerAsync($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", CancellationToken.None);

    internal string ConnectionStringFor(string database) =>
        new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = database,

            // Each database lives for one test: a pool per database would only keep idle connections open.
            Pooling = false,
            IncludeErrorDetail = true,
        }.ConnectionString;

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _container.DisposeAsync();

    private async Task<string> BuildTemplateAsync(DatabaseTemplate template)
    {
        var name = NextName("template");
        await ExecuteOnServerAsync($"CREATE DATABASE {name} TEMPLATE template0", CancellationToken.None);
        await ExecuteAsync(ConnectionStringFor(name), template.Script, CancellationToken.None);

        // CREATE DATABASE ... TEMPLATE fails while anyone is connected to the source.
        await ExecuteOnServerAsync($"ALTER DATABASE {name} WITH ALLOW_CONNECTIONS false", CancellationToken.None);
        return name;
    }

    private string NextName(string prefix) =>
        string.Create(CultureInfo.InvariantCulture, $"pgdt_{prefix}_{Interlocked.Increment(ref _databaseCount)}");

    private Task ExecuteOnServerAsync(string sql, CancellationToken cancellationToken) =>
        ExecuteAsync(ConnectionStringFor("postgres"), sql, cancellationToken);

    internal static async Task ExecuteAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await ExecuteAsync(connection, sql, cancellationToken);
    }

    /// <summary>Runs a script, which may hold several statements: all of them or none.</summary>
    public static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        // Npgsql cuts a text at each semicolon, even between BEGIN ATOMIC and END, but not the commands of a batch.
        var script = PostgresSqlParser.Instance.ParseScript(SourceText.From(sql));
        if (script.Errors.Count > 0)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return;
        }

        await using var batch = new NpgsqlBatch(connection);
        foreach (var statement in script.Statements)
        {
            batch.BatchCommands.Add(new(statement.Text));
        }

        if (batch.BatchCommands.Count > 0)
        {
            await batch.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
