using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.Threading;
using Nerdbank.Streams;
using StreamJsonRpc;

namespace PGDT.LanguageServer.Tests;

/// <summary>A client that only knows JSON, like the real ones.</summary>
internal sealed class TestClient : System.IAsyncDisposable
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\n", Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly TestWorkspace _workspace;
    private readonly Session _session;
    private readonly Task<bool> _running;
    private readonly JsonRpc _rpc;
    private readonly NonConcurrentSynchronizationContext _notificationQueue = new(sticky: false);
    private readonly Dictionary<string, JsonArray> _diagnostics = [];
    private readonly List<string> _notifications = [];
    private int _version;

    public TestClient(TestWorkspace workspace)
    {
        _workspace = workspace;
        var (client, server) = FullDuplexStream.CreatePair();
        _session = new(workspace.Server, server, server, workspace.Log);
        _running = _session.RunAsync();
        _rpc = new(new HeaderDelimitedMessageHandler(client, client, new SystemTextJsonFormatter())) { SynchronizationContext = _notificationQueue };
        _rpc.AddLocalRpcMethod("textDocument/publishDiagnostics", new Action<JsonElement, JsonElement>((uri, diagnostics) =>
        {
            lock (_diagnostics)
            {
                _diagnostics[PathOf(uri.GetString()!)] = JsonNode.Parse(diagnostics.GetRawText())!.AsArray();
            }
        }));
        foreach (var method in new[] { "pgdt/projectChanged", "pgdt/projectRemoved", "pgdt/renamePlaces", "window/showMessage", "window/logMessage", "client/registerCapability" })
        {
            Action<JsonElement> record = parameters =>
            {
                lock (_notifications)
                {
                    _notifications.Add($"{method} {Unescape(parameters)}");
                }
            };
            _rpc.AddLocalRpcMethod(record.Method, record.Target, new(method) { UseSingleObjectParameterDeserialization = true });
        }

        _rpc.StartListening();
    }

    public JsonNode? Capabilities { get; set; }

    /// <summary>The last Diagnostics of each file: <c>path(line,column) code text</c>, with numbers from 1.</summary>
    public string Diagnostics
    {
        get
        {
            lock (_diagnostics)
            {
                return string.Join('\n', _diagnostics.OrderBy(file => file.Key, StringComparer.Ordinal).SelectMany(file => file.Value.Select(item => $"{file.Key}{Show(item!["range"]!["start"]!)} {item["code"]} {item["message"]}")));
            }
        }
    }

    public string[] Notifications
    {
        get
        {
            lock (_notifications)
            {
                return [.. _notifications];
            }
        }
    }

    public JsonArray RawDiagnostics(string path)
    {
        lock (_diagnostics)
        {
            return _diagnostics[path];
        }
    }

    public Task<JsonNode?> CallAsync(string method, object? parameters = null) => CancelAsync(method, parameters, TestContext.Current.CancellationToken);

    /// <summary>Calls a method, and can change its mind.</summary>
    public Task<JsonNode?> CancelAsync(string method, object? parameters, CancellationToken cancellationToken) =>
        _rpc.InvokeWithParameterObjectAsync<JsonNode?>(method, parameters, cancellationToken);

    public Task NotifyAsync(string method, object parameters) => _rpc.NotifyWithParameterObjectAsync(method, parameters);

    /// <summary>Waits until the server did what it was told, and said it.</summary>
    public async Task SettleAsync()
    {
        // An answer comes after what was sent before it.
        await CallAsync("pgdt/projects");
        await _workspace.Server.IdleAsync();
        await CallAsync("pgdt/projects");

        // An answer does not wait for the notifications that came before it: they are in this queue.
        var isDone = new TaskCompletionSource();
        _notificationQueue.Post(_ => isDone.SetResult(), null);
        await isDone.Task;
    }

    public Task OpenAsync(string path, string text) =>
        NotifyAsync("textDocument/didOpen", new { textDocument = new { uri = _workspace.Uri(path), languageId = "sql", version = ++_version, text } });

    public Task ReplaceAsync(string path, string text) =>
        NotifyAsync("textDocument/didChange", new { textDocument = new { uri = _workspace.Uri(path), version = ++_version }, contentChanges = new[] { new { text } } });

    public Task EditAsync(string path, params (int Line, int Character, int EndLine, int EndCharacter, string Text)[] changes) =>
        NotifyAsync("textDocument/didChange", new
        {
            textDocument = new { uri = _workspace.Uri(path), version = ++_version },
            contentChanges = changes.Select(change => new { range = new { start = new { line = change.Line, character = change.Character }, end = new { line = change.EndLine, character = change.EndCharacter } }, text = change.Text }),
        });

    public Task CloseAsync(string path) => NotifyAsync("textDocument/didClose", new { textDocument = new { uri = _workspace.Uri(path) } });

    /// <summary>Tells the server that files changed: 1 created, 2 changed, 3 deleted.</summary>
    public Task FilesChangedAsync(params (string Path, int Type)[] changes) =>
        NotifyAsync("workspace/didChangeWatchedFiles", new { changes = changes.Select(change => new { uri = _workspace.Uri(change.Path), type = change.Type }) });

    /// <summary>Asks something about the first place that a text has in a file, or about the one where <c>|</c> is in it.</summary>
    public Task<JsonNode?> AskAsync(string method, string path, string text, string? newName = null)
    {
        var content = File.ReadAllText(_workspace[path]);
        var shift = Math.Max(text.IndexOf('|', StringComparison.Ordinal), 0);
        var offset = content.IndexOf(text.Replace("|", "", StringComparison.Ordinal), StringComparison.Ordinal);
        offset.Should().BeGreaterThanOrEqualTo(0);
        var before = content[..(offset + shift)].Split('\n');
        var position = new { line = before.Length - 1, character = before[^1].Length };
        return CallAsync(method, new { textDocument = new { uri = _workspace.Uri(path) }, position, range = new { start = position, end = position }, newName, context = new { includeDeclaration = true } });
    }

    /// <summary>The same, with the answer as places: <c>path(line,column)</c>.</summary>
    public async Task<string> PlacesAsync(string method, string path, string text) =>
        string.Join(' ', (await AskAsync(method, path, text))!.AsArray().Select(place => PathOf((string)place!["uri"]!) + Show(place["range"]!["start"]!)));

    /// <summary>Writes a file, with <c>|</c> where the user is, and asks about this place.</summary>
    public async Task<JsonNode?> AskWhileWritingAsync(string method, string path, string text)
    {
        var before = text[..text.IndexOf('|', StringComparison.Ordinal)].Split('\n');
        await OpenAsync(path, text.Remove(text.IndexOf('|', StringComparison.Ordinal), 1));
        return await CallAsync(method, new { textDocument = new { uri = _workspace.Uri(path) }, position = new { line = before.Length - 1, character = before[^1].Length } });
    }

    /// <summary>What the server proposes at the place of <c>|</c>, the first ones.</summary>
    public async Task<string> CompleteAsync(string text, int count = 8, string path = "edit.sql") =>
        string.Join(' ', (await AskWhileWritingAsync("textDocument/completion", path, text))!["items"]!.AsArray().OrderBy(item => (string?)item!["sortText"], StringComparer.Ordinal).Take(count).Select(item => ((string)item!["label"]!).Replace(' ', '_')));

    /// <summary>Renames what is at a place of a file, and does what the server answers.</summary>
    public async Task RenameAsync(string path, string text, string name) => await ApplyAsync((await AskAsync("textDocument/rename", path, text, name))!);

    /// <summary>What the server can write at a place: <c>*</c> for the preferred ones, <c>-</c> for those that are disabled.</summary>
    public async Task<string> ActionsAsync(string path, string text) =>
        string.Join('\n', (await AskAsync("textDocument/codeAction", path, text))!.AsArray().Select(action => (action!["isPreferred"] is null ? "" : "* ") + (action["disabled"] is null ? "" : "- ") + action["title"]));

    /// <summary>Does the action whose title starts with a text.</summary>
    public async Task ActAsync(string path, string text, string title) =>
        await ApplyAsync((await AskAsync("textDocument/codeAction", path, text))!.AsArray().Single(action => ((string)action!["title"]!).StartsWith(title, StringComparison.Ordinal))!["edit"]!);

    /// <summary>Changes the files as an editor does, and saves them.</summary>
    public async Task ApplyAsync(JsonNode edit)
    {
        var changed = new List<(string, int)>();
        foreach (var change in edit["documentChanges"]!.AsArray())
        {
            if ((string?)change!["kind"] == "create")
            {
                var created = _workspace[PathOf((string)change["uri"]!)];
                File.Exists(created).Should().BeFalse();
                Directory.CreateDirectory(Path.GetDirectoryName(created)!);
                await File.WriteAllTextAsync(created, "", TestContext.Current.CancellationToken);
                changed.Add((PathOf((string)change["uri"]!), 1));
                continue;
            }

            var path = PathOf((string)change["textDocument"]!["uri"]!);
            var text = PGDT.Text.SourceText.From(await File.ReadAllTextAsync(_workspace[path], TestContext.Current.CancellationToken));
            var result = text.Text;
            foreach (var item in change["edits"]!.AsArray().OrderByDescending(item => At(item!["range"]!["start"]!)))
            {
                result = string.Concat(result.AsSpan(0, At(item!["range"]!["start"]!)), (string)item["newText"]!, result.AsSpan(At(item["range"]!["end"]!)));
            }

            _workspace.File(path, result);
            changed.Add((path, 2));

            int At(JsonNode position) => text.GetOffset(new((int)position["line"]!, (int)position["character"]!));
        }

        await FilesChangedAsync([.. changed]);
        await SettleAsync();
    }

    public async Task<string?> HoverAsync(string path, string text) => (string?)(await AskAsync("textDocument/hover", path, text))?["contents"]!["value"];

    public string PathOf(string uri) => FilePath.FromUri(uri) is { } path ? Path.GetRelativePath(_workspace.Directory, path).Replace('\\', '/') : uri;

    /// <summary>Leaves as the protocol says.</summary>
    public async Task<bool> LeaveAsync()
    {
        await CallAsync("shutdown");
        await _rpc.NotifyAsync("exit");
        return await _running;
    }

    public async ValueTask DisposeAsync()
    {
        _rpc.Dispose();
        await _running;
        await _session.DisposeAsync();
    }

    /// <summary>JSON for a snapshot, without the folder of the test.</summary>
    public string Indent(JsonNode node) => IndentAll(node).Replace(_workspace.Uri("") + "/", "", StringComparison.Ordinal);

    public static string IndentAll(JsonNode node) => node.ToJsonString(Indented) + "\n";

    private string Unescape(JsonElement parameters) => parameters.GetRawText().Replace(_workspace.Uri("") + "/", "", StringComparison.Ordinal);

    private static string Show(JsonNode position) => $"({(int)position["line"]! + 1},{(int)position["character"]! + 1})";
}
