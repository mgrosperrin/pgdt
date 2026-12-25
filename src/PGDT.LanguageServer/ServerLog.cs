using System.Globalization;

namespace PGDT.LanguageServer;

/// <summary>
/// What the server did, for someone who looks for a problem. It never has the text of a script, nor what a connection
/// needs: only names of methods, paths, times and exceptions (rule C10).
/// </summary>
internal sealed class ServerLog : IDisposable
{
    private readonly StreamWriter? _writer;

    private ServerLog(StreamWriter? writer) => _writer = writer;

    /// <summary>Gets each line, for the output channel of a client.</summary>
    public event Action<string>? Written;

    /// <summary>Opens a file, one for each process. Without a file, there is still the output channel of the client.</summary>
    /// <param name="path">Where, or <see langword="null"/> for a file in the temporary folder.</param>
    public static ServerLog Create(string? path)
    {
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.Read };
            if (path is null)
            {
                // Everybody can write in the temporary folder of Linux: the file must be a new one, that nobody else reads.
                path = Path.Combine(Path.GetTempPath(), $"pgdt-{Environment.UserName}", $"language-server-{DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}-{Environment.ProcessId}.log");
                options.Mode = FileMode.CreateNew;
                if (!OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            return new(new(path, options) { AutoFlush = true });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new(null);
        }
    }

    /// <summary>Writes a line.</summary>
    public void Write(string text)
    {
        Written?.Invoke(text);
        if (_writer is not null)
        {
            lock (_writer)
            {
                _writer.WriteLine($"{DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} {text}");
            }
        }
    }

    public void Dispose() => _writer?.Dispose();
}
