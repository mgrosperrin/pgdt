using System.Globalization;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Npgsql;
using PGDT.Core.Diagnostics;

namespace PGDT.Database;

/// <summary>How to reach a database. Nothing that it shows has a secret (rule C10).</summary>
public sealed partial class DatabaseConnection : IAsyncDisposable
{
    /// <summary>PGDT0009: a connection string that cannot be read.</summary>
    public static readonly DiagnosticDescriptor WrongConnectionString = new("PGDT0009", DiagnosticSeverity.Error);

    /// <summary>PGDT0010: no connection.</summary>
    public static readonly DiagnosticDescriptor CannotConnect = new("PGDT0010", DiagnosticSeverity.Error);

    /// <summary>PGDT0015: a service that no file has, or whose settings cannot be read.</summary>
    public static readonly DiagnosticDescriptor ServiceFile = new("PGDT0015", DiagnosticSeverity.Error);

    /// <summary>PGDT0027: a token on a connection that others can read.</summary>
    public static readonly DiagnosticDescriptor TokenWithoutSsl = new("PGDT0027", DiagnosticSeverity.Error);

    private const string Hidden = "***";
    private static readonly TimeSpan DefaultStatementTimeout = TimeSpan.FromMinutes(5);

    private readonly string? _password;

    private DatabaseConnection(NpgsqlConnectionStringBuilder settings)
    {
        // One quiet connection is enough, and a pool would keep it open after the work.
        settings.Pooling = false;
        StatementTimeout = settings.ShouldSerialize("Command Timeout") ? TimeSpan.FromSeconds(settings.CommandTimeout) : DefaultStatementTimeout;

        // The server stops a statement by itself. The client only waits a little longer, in case it does not.
        settings.CommandTimeout = StatementTimeout == TimeSpan.Zero ? 0 : (int)StatementTimeout.TotalSeconds + 10;
        settings.ApplicationName ??= "pgdt";
        _password = settings.Password;
        Name = settings.Database ?? settings.Username ?? "postgres";
        Description = string.Create(CultureInfo.InvariantCulture, $"{settings.Host}:{settings.Port}/{Name}");
        DataSource = NpgsqlDataSource.Create(settings);
    }

    /// <summary>The name of the database.</summary>
    public string Name { get; }

    /// <summary>The server and the database, for messages.</summary>
    public string Description { get; }

    /// <summary>How long a statement can take. Zero: as long as it needs.</summary>
    public TimeSpan StatementTimeout { get; }

    /// <summary>Opens connections. Its exceptions must go through <see cref="Explain"/> before anyone sees them.</summary>
    private NpgsqlDataSource DataSource { get; }

    /// <summary>Whether an exception is a failure of the server or of the network, and not a bug.</summary>
    public static bool IsFailure(Exception exception) => exception is NpgsqlException or SocketException or IOException or TimeoutException;

    /// <summary>What to tell the user about a failure of the server.</summary>
    public Diagnostic Failure(Exception exception) => new(DatabaseReader.CannotRead, null, DatabaseMessages.PGDT0012(Description, Explain(exception)));

    /// <summary>Connects to the server.</summary>
    /// <returns><see langword="null"/> after a Diagnostic.</returns>
    public async Task<NpgsqlConnection?> OpenAsync(DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        try
        {
            return await DataSource.OpenConnectionAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            // Npgsql only checks some values, such as the port, when it uses them.
            diagnostics.Add(new(WrongConnectionString, null, DatabaseMessages.PGDT0009()));
            return null;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsFailure(exception))
        {
            diagnostics.Add(new(CannotConnect, null, DatabaseMessages.PGDT0010(Description, Explain(exception))));
            return null;
        }
    }

    /// <summary>
    /// Prepares a connection. What the connection string does not say comes from the service that <c>PGSERVICE</c> names,
    /// then from the other environment variables of PostgreSQL, as with psql.
    /// </summary>
    /// <param name="connectionString">In the format of Npgsql, or nothing.</param>
    /// <param name="password">A password that wins over the others, or nothing.</param>
    /// <param name="environment">Gives the value of an environment variable.</param>
    /// <param name="diagnostics">Where to report what is wrong.</param>
    /// <param name="isToken">Whether the password is a token: whoever reads it can use it on other servers.</param>
    /// <returns><see langword="null"/> after a Diagnostic.</returns>
    public static DatabaseConnection? Create(
        string? connectionString, string? password, Func<string, string?> environment, DiagnosticBag diagnostics, bool isToken = false)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(diagnostics);
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString);
            if (environment("PGSERVICE") is { Length: > 0 } service)
            {
                if (PostgresService.Read(service, environment, out var problem) is not { } values)
                {
                    diagnostics.Add(new(ServiceFile, null, DatabaseMessages.PGDT0015(service, problem!)));
                    return null;
                }

                foreach (var (keyword, value) in values)
                {
                    Set(settings, keyword, value);
                }
            }

            foreach (var (variable, keyword) in Variables)
            {
                Set(settings, keyword, environment(variable));
            }

            if (password is not null)
            {
                settings.Password = password;
            }

            // As psql does: the authorities of the system are only worth something when the server is checked.
            if (settings.RootCertificate == "system")
            {
                settings.RootCertificate = null;
                if (settings.ShouldSerialize("SSL Mode") && settings.SslMode != SslMode.VerifyFull)
                {
                    throw new ArgumentException("A weak SSL mode");
                }

                settings.SslMode = SslMode.VerifyFull;
            }

            // With spaces in the place of semicolons, all the text is in the first setting. The next ones can be secret.
            if (new[] { settings.Host, settings.Database, settings.Username }.Any(value => value is not null && OtherSetting().IsMatch(value)))
            {
                throw new ArgumentException("Several settings in one");
            }

            if (isToken)
            {
                settings.SslMode = settings.ShouldSerialize("SSL Mode") ? settings.SslMode : SslMode.VerifyFull;
                if (settings.SslMode is SslMode.Disable or SslMode.Allow or SslMode.Prefer)
                {
                    diagnostics.Add(new(TokenWithoutSsl, null, DatabaseMessages.PGDT0027()));
                    return null;
                }
            }

            settings.Host = string.IsNullOrEmpty(settings.Host) ? "localhost" : settings.Host;
            return new(settings);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidCastException or OverflowException or NotSupportedException or InvalidOperationException)
        {
            // Not the words of the exception: they quote the text, where a part of a password can look like a keyword.
            diagnostics.Add(new(WrongConnectionString, null, DatabaseMessages.PGDT0009()));
            return null;
        }
    }

    [GeneratedRegex(@"\s\w+\s*=")]
    private static partial Regex OtherSetting();

    /// <summary>Gives a setting its value, when nothing gave it one before.</summary>
    private static void Set(NpgsqlConnectionStringBuilder settings, string keyword, string? value)
    {
        if (value is { Length: > 0 } && !settings.ShouldSerialize(keyword))
        {
            // PostgreSQL writes verify-full and scram-sha-256, Npgsql VerifyFull and ScramSHA256.
            settings[keyword] = keyword switch
            {
                "SSL Mode" => value.Replace("-", "", StringComparison.Ordinal),
                "Require Auth" => string.Join(',', value.Split(',').Select(item => AuthenticationMethods.GetValueOrDefault(item.Trim(), item))),
                _ => value,
            };
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => DataSource.DisposeAsync();

    /// <summary>What a server or Npgsql says about a failure, without the password.</summary>
    public string Explain(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var cause = exception;
        while (cause is not PostgresException && cause.InnerException is { } inner)
        {
            cause = inner;
        }

        var text = (cause is PostgresException { MessageText: var message } ? message : cause.Message).TrimEnd('.');
        return string.IsNullOrEmpty(_password) ? text : text.Replace(_password, Hidden, StringComparison.Ordinal);
    }

    // As PostgreSQL writes them, and as Npgsql does. It refuses the others.
    private static readonly Dictionary<string, string> AuthenticationMethods = new()
    {
        ["password"] = "Password",
        ["md5"] = "MD5",
        ["gss"] = "GSS",
        ["sspi"] = "SSPI",
        ["scram-sha-256"] = "ScramSHA256",
        ["none"] = "None",
    };

    // Npgsql reads some of them itself, but not all, and only from the environment of the process.
    private static readonly (string Variable, string Keyword)[] Variables =
    [
        ("PGHOST", "Host"), ("PGPORT", "Port"), ("PGDATABASE", "Database"), ("PGUSER", "Username"), ("PGPASSWORD", "Password"),
        ("PGPASSFILE", "Passfile"), ("PGSSLMODE", "SSL Mode"), ("PGSSLROOTCERT", "Root Certificate"), ("PGCONNECT_TIMEOUT", "Timeout"),
        ("PGAPPNAME", "Application Name"), ("PGCHANNELBINDING", "Channel Binding"), ("PGSSLNEGOTIATION", "SSL Negotiation"), ("PGREQUIREAUTH", "Require Auth"),
        ("PGTARGETSESSIONATTRS", "Target Session Attributes"),
    ];
}
