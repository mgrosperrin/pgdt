using System.Collections.Frozen;
using PGDT.Core.Messages;

namespace PGDT.Database;

/// <summary>Reads the settings of a service from <c>pg_service.conf</c>, as the programs of PostgreSQL do.</summary>
internal static class PostgresService
{
    private const string FileName = "pg_service.conf";

    // What the settings of PostgreSQL are for Npgsql.
    private static readonly FrozenDictionary<string, string> Keywords = new Dictionary<string, string>
    {
        ["host"] = "Host",
        ["port"] = "Port",
        ["dbname"] = "Database",
        ["user"] = "Username",
        ["password"] = "Password",
        ["passfile"] = "Passfile",
        ["options"] = "Options",
        ["connect_timeout"] = "Timeout",
        ["application_name"] = "Application Name",
        ["sslmode"] = "SSL Mode",
        ["sslnegotiation"] = "SSL Negotiation",
        ["sslrootcert"] = "Root Certificate",
        ["sslcert"] = "SSL Certificate",
        ["sslkey"] = "SSL Key",
        ["sslpassword"] = "SSL Password",
        ["channel_binding"] = "Channel Binding",
        ["gssencmode"] = "GSS Encryption Mode",
        ["krbsrvname"] = "Kerberos Service Name",
        ["target_session_attrs"] = "Target Session Attributes",
    }.ToFrozenDictionary();

    // They change nothing for one short connection that PGDT controls.
    private static readonly FrozenSet<string> Ignored =
        ["client_encoding", "fallback_application_name", "keepalives", "keepalives_idle", "keepalives_interval", "keepalives_count", "tcp_user_timeout"];

    /// <summary>Finds a service.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="environment">Gives the value of an environment variable.</param>
    /// <param name="problem">Why it cannot be used. It has nothing of the file: a line can have a password.</param>
    /// <returns>Its settings with the keywords of Npgsql, or <see langword="null"/>.</returns>
    public static IReadOnlyList<(string Keyword, string Value)>? Read(string name, Func<string, string?> environment, out Message? problem)
    {
        problem = null;
        foreach (var path in FindFiles(environment))
        {
            string[] lines;
            try
            {
                lines = File.ReadAllLines(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                problem = DatabaseMessages.ServiceUnreadable(path);
                return null;
            }

            var values = Read(name, path, lines, out problem);
            if (values is not null || problem is not null)
            {
                return values;
            }
        }

        problem = DatabaseMessages.ServiceMissing();
        return null;
    }

    private static List<(string Keyword, string Value)>? Read(string name, string path, string[] lines, out Message? problem)
    {
        problem = null;
        List<(string Keyword, string Value)>? values = null;
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (line is "" or ['#', ..])
            {
                continue;
            }

            if (line[0] == '[')
            {
                if (values is not null)
                {
                    break;
                }

                values = line == $"[{name}]" ? [] : null;
                continue;
            }

            if (values is null)
            {
                continue;
            }

            var parts = line.Split('=', 2);
            if (parts.Length == 2 && Keywords.TryGetValue(parts[0], out var keyword))
            {
                values.Add((keyword, parts[1]));
            }
            else if (parts.Length < 2 || !Ignored.Contains(parts[0]))
            {
                problem = DatabaseMessages.ServiceLine(index + 1, path);
                return null;
            }
        }

        return values;
    }

    /// <summary>The files that exist, the one of the user first.</summary>
    private static IEnumerable<string> FindFiles(Func<string, string?> environment)
    {
        // A file that the user names must be there.
        var user = environment("PGSERVICEFILE") is { Length: > 0 } file ? file
            : OperatingSystem.IsWindows() ? InFolder("APPDATA", "postgresql", "." + FileName)
            : InFolder("HOME", "." + FileName);
        if (user is not null && (user == environment("PGSERVICEFILE") || File.Exists(user)))
        {
            yield return user;
        }

        if (InFolder("PGSYSCONFDIR", FileName) is { } system && File.Exists(system))
        {
            yield return system;
        }

        string? InFolder(string variable, params ReadOnlySpan<string> names) =>
            environment(variable) is { Length: > 0 } folder ? Path.Combine([folder, .. names]) : null;
    }
}
