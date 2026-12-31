using System.Text.Json;

namespace PGDT.VisualStudio.Database;

/// <summary>A connection that a person saved. It never has its password. Auth is password or entra.</summary>
internal sealed record Connection(string Id, string Name, string Host, int Port, string Database, string User, string SslMode, string Auth)
{
    public static IReadOnlyList<string> SslModes { get; } = ["Prefer", "Require", "VerifyCA", "VerifyFull", "Disable"];

    /// <summary>Without the password, which has its own way to pgdt. In quotes, a value cannot add a keyword.</summary>
    public string ToConnectionString() => $"Host={Quote(Host)};Port={Port};Database={Quote(Database)};Username={Quote(User)};SSL Mode={Quote(SslMode)}";

    private static string Quote(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
}

/// <summary>A place for texts with a name: the settings of Visual Studio, or its safe.</summary>
internal interface ITextStore
{
    string? Get(string key);

    void Set(string key, string value);

    void Remove(string key);
}

/// <summary>The connections. The settings have everything except the passwords, which are in the safe.</summary>
internal sealed class Connections(ITextStore settings, ITextStore safe)
{
    private const string Key = "Connections";

    // Those that a person did not want to save. They go with Visual Studio.
    private readonly Dictionary<string, string> _passwords = [];

    /// <summary>A connection was added, changed or deleted.</summary>
    public event Action? Changed;

    public IReadOnlyList<Connection> All =>
        settings.Get(Key) is { } json ? [.. JsonSerializer.Deserialize<Connection[]>(json)!.OrderBy(connection => connection.Name, StringComparer.OrdinalIgnoreCase)] : [];

    public Connection? Find(string id) => All.FirstOrDefault(connection => connection.Id == id);

    /// <summary>The one that a publish profile or a comparison names.</summary>
    public Connection? Named(string name) => All.FirstOrDefault(connection => connection.Name == name);

    public void Save(Connection connection)
    {
        // The password was for another server or another user: it must not go to this one.
        if (Find(connection.Id) is { } old && (old.Host, old.Port, old.User) != (connection.Host, connection.Port, connection.User))
        {
            Forget(connection.Id);
        }

        settings.Set(Key, JsonSerializer.Serialize(All.Where(other => other.Id != connection.Id).Append(connection)));
        Changed?.Invoke();
    }

    public void Delete(string id)
    {
        settings.Set(Key, JsonSerializer.Serialize(All.Where(connection => connection.Id != id)));
        Forget(id);
        Changed?.Invoke();
    }

    public string? PasswordOf(string id) => _passwords.TryGetValue(id, out var password) ? password : safe.Get(id);

    /// <summary>Keeps a password in the safe, or only until Visual Studio closes.</summary>
    public void SetPassword(string id, string password, bool isSaved)
    {
        if (isSaved)
        {
            // Windows can refuse it: the old one is still there then.
            safe.Set(id, password);
            _passwords.Remove(id);
        }
        else
        {
            safe.Remove(id);
            _passwords[id] = password;
        }
    }

    private void Forget(string id)
    {
        _passwords.Remove(id);
        safe.Remove(id);
    }
}
