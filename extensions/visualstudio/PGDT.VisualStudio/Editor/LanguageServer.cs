using System.ComponentModel.Composition;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Microsoft.VisualStudio.LanguageServer.Client;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.Utilities;
using StreamJsonRpc;

namespace PGDT.VisualStudio.Editor;

/// <summary>
/// Starts the language server when the first script of a database project opens. Visual Studio talks to it, and stops it with
/// the solution.
/// </summary>
[Export(typeof(ILanguageClient))]
[Export(typeof(LanguageServer))]
[ContentType(ScriptContentType.Name)]
[RunOnContext(RunningContext.RunOnHost)]
internal sealed class LanguageServer : ILanguageClient, ILanguageClientCustomMessage2
{
    private const int ProtocolVersion = 1;
    private readonly ServerMessages _messages = new();
    private readonly Stopwatch _lastFall = new();
    private int _falls;
    private Process? _process;
    // Ends when the output has said that the program stopped.
    private AsyncManualResetEvent _stopped = new();
    private JsonRpc? _rpc;
    private bool _isReady;

    public LanguageServer() => OpenProjects.Changed += OnProjectsChanged;

    public event AsyncEventHandler<EventArgs>? StartAsync;

    public event AsyncEventHandler<EventArgs>? StopAsync;

    public string Name => Texts.LanguageServer;

    public IEnumerable<string>? ConfigurationSections => null;

    /// <summary>The language, and our projects: without them, the server would read all those under the folder of the solution.</summary>
    public object InitializationOptions => new { locale = Texts.Language, folders = OpenProjects.Files.Select(ToFolder).ToArray() };

    public IEnumerable<string>? FilesToWatch => null;

    public bool ShowNotificationOnInitializeFailed => true;

    public object MiddleLayer => _messages;

    public object CustomMessageTarget { get; } = new ServerNotifications();

    /// <summary>What the program is called, for this processor.</summary>
    /// <param name="program">Its name, without an extension.</param>
    public static string PathOf(string program) => Path.Combine(
        Path.GetDirectoryName(typeof(LanguageServer).Assembly.Location)!, "programs", RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64", program + ".exe");

    public async Task<Connection?> ActivateAsync(CancellationToken token)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
        var options = PgdtPackage.Options<ServerOptions>();
        _messages.LogLevel = options.ServerLog;
        await TaskScheduler.Default;
        var path = options.ServerPath is { Length: > 0 } other ? other : PathOf("pgdt-language-server");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(Texts.NoProgram(path));
        }

        var process = new Process
        {
            StartInfo = new(path) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true },
            EnableRaisingEvents = true,
        };
        // The runtime writes there when the server falls. The server itself writes nothing.
        var hasException = false;
        process.ErrorDataReceived += (_, line) =>
        {
            if (line.Data is { Length: > 0 } text && ServerText.Safe(text, ref hasException) is { } safe)
            {
                Output.Write(safe);
            }
        };
        var stopped = _stopped = new();
        process.Exited += (_, _) => OnExitedAsync(process, stopped).FileAndForget("pgdt/exited");
        process.Start();
        _process = process;
        process.BeginErrorReadLine();
        Output.Write(Texts.ServerStarted(path));
        return new(process.StandardOutput.BaseStream, process.StandardInput.BaseStream);
    }

    public Task OnLoadedAsync() => StartAsync.InvokeAsync(this, EventArgs.Empty);

    public Task AttachForCustomMessageAsync(JsonRpc rpc)
    {
        _isReady = false;
        _messages.Restart();
        _messages.Rpc = _rpc = rpc;
        return Task.CompletedTask;
    }

    public async Task OnServerInitializedAsync()
    {
        _isReady = true;
        // Projects can open or close while the server starts.
        foreach (var project in OpenProjects.Files)
        {
            await NotifyProjectAsync(project, true);
        }

        await _messages.HideBuildErrorsAsync();
        if (_rpc is { } rpc && (await rpc.InvokeAsync<ProjectList>("pgdt/projects")).ProtocolVersion != ProtocolVersion)
        {
            Output.Write(Texts.OtherServerVersion);
            await Output.ShowAsync();
        }
    }

    public Task<InitializationFailureContext?> OnServerInitializeFailedAsync(ILanguageClientInitializationInfo initializationState)
    {
        Output.Write(initializationState.InitializationException?.Message ?? initializationState.StatusMessage ?? "");
        return Task.FromResult<InitializationFailureContext?>(new() { FailureMessage = Texts.ServerCannotStart });
    }

    /// <summary>Starts it again, with the options of now.</summary>
    public async Task RestartAsync()
    {
        // It ends because we ask it.
        var (hadServer, stopped) = (_process is not null, _stopped);
        _process = null;
        await StopAsync.InvokeAsync(this, EventArgs.Empty);
        if (hadServer)
        {
            try
            {
                // Or the output would say that the new one started, then that the old one stopped: a person would think that none is left.
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await stopped.WaitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                // It takes its time. The new one does not need it.
            }
        }

        await StartAsync.InvokeAsync(this, EventArgs.Empty);
    }

    // The server takes a project in the place of a folder. A folder would also have projects that are not in the solution.
    private static object ToFolder(string project) => new { uri = new Uri(project).AbsoluteUri, name = Path.GetFileNameWithoutExtension(project) };

    /// <summary>Starts it again when it falls, but not for ever.</summary>
    private async Task OnExitedAsync(Process process, AsyncManualResetEvent stopped)
    {
        var code = process.ExitCode;
        await Output.AppendAsync(Texts.ServerStopped(code));
        stopped.Set();
        process.Dispose();
        if (_process != process)
        {
            return;
        }

        _isReady = false;
        await _messages.ForgetErrorsAsync();
        // Visual Studio can also have started another one, or closed the solution.
        await Task.Delay(TimeSpan.FromSeconds(2));
        if (code == 0 || _process != process || OpenProjects.Files.Count == 0)
        {
            return;
        }

        _falls = _lastFall.IsRunning && _lastFall.Elapsed < TimeSpan.FromMinutes(3) ? _falls + 1 : 1;
        _lastFall.Restart();
        if (_falls <= 5)
        {
            await StopAsync.InvokeAsync(this, EventArgs.Empty);
            await StartAsync.InvokeAsync(this, EventArgs.Empty);
        }
    }

    private void OnProjectsChanged(string project, bool isOpen)
    {
        if (_isReady)
        {
            NotifyProjectAsync(project, isOpen).FileAndForget("pgdt/projects");
        }
    }

    private async Task NotifyProjectAsync(string project, bool isOpen)
    {
        object[] folders = [ToFolder(project)];
        try
        {
            await _rpc!.NotifyWithParameterObjectAsync("workspace/didChangeWorkspaceFolders", new Dictionary<string, object> { ["event"] = new { added = isOpen ? folders : [], removed = isOpen ? [] : folders } });
        }
        catch (Exception exception) when (exception is ObjectDisposedException or ConnectionLostException)
        {
            // The server stopped. The next one gets the projects when it starts.
            _isReady = false;
        }
    }

    private sealed record ProjectList([property: JsonPropertyName("protocolVersion")] int ProtocolVersion);
}
