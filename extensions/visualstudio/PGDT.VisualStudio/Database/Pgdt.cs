using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace PGDT.VisualStudio.Database;

/// <summary>A side of a comparison, or the target of a deployment: a project, a package or a connection.</summary>
internal sealed record Side(string Type, string Path, Connection? Connection = null)
{
    public const string ProjectType = "project";
    public const string PackageType = "package";
    public const string ConnectionType = "connection";

    public string Name => Connection?.Name ?? System.IO.Path.GetFileName(Path);

    public static Side Of(Connection connection) => new(ConnectionType, "", connection);

    /// <summary>A project or a package, from the end of its name.</summary>
    public static Side Of(string path) => new(path.EndsWith(".pgpac", StringComparison.OrdinalIgnoreCase) ? PackageType : ProjectType, path);
}

/// <summary>What pgdt or the extension has to say to a person.</summary>
internal sealed class Failure(string message) : Exception(message);

/// <summary>What the commands need of Visual Studio. The tests have their own.</summary>
internal interface IWorkbench
{
    /// <summary>The path of pgdt.</summary>
    string Program { get; }

    /// <summary>The folder where pgdt works.</summary>
    string Folder { get; }

    string Language { get; }

    /// <summary>pgdt reads the disk, so what a person changed must be there.</summary>
    Task SaveAllAsync();

    /// <summary>The password of a connection, or nothing when the person closes the question.</summary>
    Task<string?> AskPasswordAsync(Connection connection);

    /// <summary>Opens a text that is in no file of the person.</summary>
    Task ShowTextAsync(string name, string text);

    /// <summary>Writes in the Output window.</summary>
    void Log(string line);
}

/// <summary>What a command answered: its exit code, and its result when it could write one.</summary>
internal sealed record Run<T>(int Code, T? Result)
    where T : Result;

/// <summary>Runs pgdt with what it must know: the language, the passwords.</summary>
internal sealed class Pgdt(IWorkbench workbench, Connections connections)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly UTF8Encoding Utf8 = new(false);

    public IWorkbench Workbench => workbench;

    public Connections Connections => connections;

    /// <summary>The arguments of the sides, and their passwords in the order in which pgdt reads them.</summary>
    /// <exception cref="OperationCanceledException">The person did not give a password.</exception>
    public async Task<(List<string> Arguments, List<string> Passwords)> SidesAsync(params (string Name, Side Side)[] sides)
    {
        var (arguments, passwords) = (new List<string>(), new List<string>());
        var kinds = sides.Select(side => side.Side.Connection?.Auth).OfType<string>().Distinct().ToList();
        if (kinds.Count > 1)
        {
            throw new Failure(Texts.Get("TwoKindsOfConnections"));
        }

        foreach (var (name, side) in sides)
        {
            arguments.Add("--" + name);
            arguments.Add(side.Connection?.ToConnectionString() ?? side.Path);
            if (side.Connection is { Auth: "password" } connection)
            {
                var password = connections.PasswordOf(connection.Id);
                if (password is null)
                {
                    password = await workbench.AskPasswordAsync(connection) ?? throw new OperationCanceledException();
                }

                passwords.Add(password);
            }
        }

        if (kinds.Contains("entra"))
        {
            arguments.AddRange(["--auth", "entra"]);
        }

        return (arguments, passwords);
    }

    /// <summary>Runs a command until its end.</summary>
    /// <param name="arguments">The command and its options. They never have a password.</param>
    /// <param name="passwords">One for each database: they go to the standard input.</param>
    /// <param name="progress">Gets each line that pgdt says while it works.</param>
    /// <param name="cancellationToken">Stops pgdt. PostgreSQL then cancels the transaction that is open.</param>
    public async Task<Run<T>> RunAsync<T>(IEnumerable<string> arguments, IReadOnlyCollection<string> passwords, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
        where T : Result
    {
        await workbench.SaveAllAsync();
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(workbench.Program))
        {
            throw new Failure(Texts.NoProgram(workbench.Program));
        }

        List<string> all = [.. arguments, "--locale", workbench.Language, "--output", "json"];
        if (passwords.Count > 0)
        {
            all.Add("--password-stdin");
        }

        var line = CommandLine(all);
        workbench.Log("pgdt " + line);
        using var process = new Process
        {
            StartInfo = new(workbench.Program, line)
            {
                WorkingDirectory = workbench.Folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8,
            },
        };
        // Its input stays open: the end of it stops the command, as Ctrl+C does.
        process.StartInfo.Environment["PGDT_CANCEL_WITH_INPUT"] = "1";
        process.Start();
        using (cancellationToken.Register(() => _ = StopAsync(process)))
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = ReadLinesAsync(process.StandardError, said =>
            {
                workbench.Log(said);
                progress?.Report(said);
            });
            try
            {
                var secrets = Utf8.GetBytes(string.Concat(passwords.Select(password => password + "\n")));
                await process.StandardInput.BaseStream.WriteAsync(secrets, 0, secrets.Length, CancellationToken.None);
                await process.StandardInput.BaseStream.FlushAsync(CancellationToken.None);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                // A program that stops early closes its input, and so does a person who cancels.
            }

            var text = await output;
            await errors;
            await Task.Run(process.WaitForExit, CancellationToken.None);
            cancellationToken.ThrowIfCancellationRequested();
            // The scripts of thousands of Differences are long.
            return new(process.ExitCode, await Task.Run(() => Read<T>(text), CancellationToken.None));
        }
    }

    /// <summary>The result of a command that did its work.</summary>
    /// <exception cref="Failure">Says what the exit code means, and the errors of the command.</exception>
    public static T Check<T>(Run<T> run)
        where T : Result => run is { Code: 0, Result: { } result } ? result
            : throw new Failure(string.Join(Environment.NewLine, new[] { run.Code is 1 or 3 or 4 ? Texts.Get("Exit_" + run.Code) : Texts.Get("ExitOther", run.Code) }.Concat(run.Result?.Errors ?? [])));

    /// <summary>The arguments as one text, that a program of Windows reads back as they were.</summary>
    public static string CommandLine(IEnumerable<string> arguments) => string.Join(" ", arguments.Select(argument =>
    {
        if (argument.Length > 0 && argument.All(letter => !char.IsWhiteSpace(letter) && letter != '"'))
        {
            return argument;
        }

        // Backslashes only need another one before a quote.
        var (result, slashes) = (new StringBuilder("\""), 0);
        foreach (var letter in argument)
        {
            result.Append('\\', letter == '"' ? slashes + 1 : 0).Append(letter);
            slashes = letter == '\\' ? slashes + 1 : 0;
        }

        return result.Append('\\', slashes).Append('"').ToString();
    }));

    private static T? Read<T>(string text)
        where T : Result
    {
        try
        {
            return JsonSerializer.Deserialize<T>(text, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task ReadLinesAsync(StreamReader reader, Action<string> found)
    {
        while (await reader.ReadLineAsync() is { } line)
        {
            found(line);
        }
    }

    /// <summary>Lets pgdt cancel what PostgreSQL does. Without an answer, it ends all the same.</summary>
    private static async Task StopAsync(Process process)
    {
        try
        {
            process.StandardInput.Close();
            await Task.Delay(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            process.Kill();
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            // It ended by itself.
        }
    }
}

/// <summary>A folder for the files of one command.</summary>
/// <param name="keep">Whether another program deletes the files.</param>
internal sealed class TemporaryFolder(bool keep = false) : IDisposable
{
    public string Path { get; } = Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pgdt-" + Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>Writes a file, and gives its path.</summary>
    public string Write(string name, string text)
    {
        var path = System.IO.Path.Combine(Path, name);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Writes the ids of some Differences: thousands of them are too long for a command.</summary>
    public string WriteSelection(IEnumerable<string> ids) => Write("selection.json", JsonSerializer.Serialize(new { schemaVersion = 1, include = ids }));

    public void Dispose()
    {
        if (!keep)
        {
            Directory.Delete(Path, true);
        }
    }
}
