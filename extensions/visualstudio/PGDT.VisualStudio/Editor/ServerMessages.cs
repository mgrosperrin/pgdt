using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using EnvDTE;
using Microsoft.VisualStudio.LanguageServer.Client;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Shell.TableControl;
using Microsoft.VisualStudio.Shell.TableManager;
using StreamJsonRpc;

namespace PGDT.VisualStudio.Editor;

/// <summary>What passes between Visual Studio and the server, where Visual Studio needs help.</summary>
internal sealed class ServerMessages : ILanguageClientMiddleLayer2<JsonElement>
{
    private const string Diagnostics = "textDocument/publishDiagnostics";
    private const string Folds = "textDocument/foldingRange";
    private const string Log = "window/logMessage";
    private const string Rename = "textDocument/rename";

    // The files that the server said something about, even that they have no error any more.
    private readonly ConcurrentDictionary<string, byte> _files = new(StringComparer.OrdinalIgnoreCase);
    // What the Error List has from servers that stopped.
    private readonly ConditionalWeakTable<object, object> _old = new();
    private int _isRefreshing;

    /// <summary>The connection, to ask what the protocol does not have.</summary>
    public JsonRpc? Rpc { get; set; }

    /// <summary>What the Output window gets.</summary>
    public ServerLogLevel LogLevel { get; set; }

    public bool CanHandle(string methodName) => methodName is Diagnostics or Folds or Log or Rename or "textDocument/definition" or "textDocument/references";

    /// <summary>Forgets what the last server said: the errors of a build are again the only ones.</summary>
    public void Restart() => _files.Clear();

    /// <summary>Takes the errors of a server that stopped out of the Error List. After a fall, Visual Studio would keep them for ever.</summary>
    public async Task ForgetErrorsAsync()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        if (Package.GetGlobalService(typeof(SVsErrorList)) is IErrorList list)
        {
            foreach (var entry in list.TableControl.Entries.Where(entry => OurErrors.IsOurs(entry) && !OurErrors.IsFromBuild(entry)).ToList())
            {
                if (OurErrors.Origin(entry) is { } origin)
                {
                    _old.GetValue(origin, _ => new());
                }
            }
        }

        Restart();
        await HideBuildErrorsAsync();
    }

    public async Task HandleNotificationAsync(string methodName, JsonElement methodParam, Func<JsonElement, Task> sendNotification)
    {
        if (methodName == Log)
        {
            // Types 1 to 3 are for a person, and 4 is what the server does.
            if (LogLevel == ServerLogLevel.Everything || methodParam.GetProperty("type").GetInt32() < 4)
            {
                Output.Write(methodParam.GetProperty("message").GetString()!);
            }

            return;
        }

        if (methodName == Diagnostics)
        {
            _files[ServerText.PathOf(methodParam.GetProperty("uri").GetString()!)] = 0;
        }

        await sendNotification(methodParam);
        if (methodName == Diagnostics)
        {
            await HideBuildErrorsAsync();
        }
    }

    public async Task<JsonElement> HandleRequestAsync(string methodName, JsonElement methodParam, Func<JsonElement, Task<JsonElement>> sendRequest)
    {
        if (methodName == Folds)
        {
            // Visual Studio gets none: ScriptFolds says why.
            var path = ServerText.PathOf(methodParam.GetProperty("textDocument").GetProperty("uri").GetString()!);
            var text = ScriptFolds.TextOf(path);
            ScriptFolds.Set(path, text, await sendRequest(methodParam));
            return JsonSerializer.SerializeToElement(Array.Empty<object>());
        }

        var result = await sendRequest(methodParam);
        return result.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? result
            : methodName == Rename ? await RefuseUnsavedAsync(result)
            : methodName is Diagnostics or Log ? result
            : await GivePackageScriptsAsync(result);
    }

    /// <summary>
    /// After a build, the Error List has an error twice: from the build and from the server. This hides the one of the build
    /// in the files that the server follows. It is also the one that would stay when a person repairs the script.
    /// </summary>
    public async Task HideBuildErrorsAsync()
    {
        // Many files can have news at the same time.
        if (Interlocked.Exchange(ref _isRefreshing, 1) == 1)
        {
            return;
        }

        await Task.Delay(100);
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        Interlocked.Exchange(ref _isRefreshing, 0);
        if (Package.GetGlobalService(typeof(SVsErrorList)) is IErrorList list)
        {
            list.TableControl.SetFilter("PGDT", new OurErrors(_files, _old));
        }
    }

    /// <summary>
    /// The server knows a project file and a refactorlog from the disk only, because Visual Studio does not send them. An
    /// edit of a file with changes that nobody saved would spoil it.
    /// </summary>
    private static async Task<JsonElement> RefuseUnsavedAsync(JsonElement edit)
    {
        var paths = edit.TryGetProperty("documentChanges", out var changes)
            ? changes.EnumerateArray().Where(change => change.TryGetProperty("textDocument", out _)).Select(change => ServerText.PathOf(change.GetProperty("textDocument").GetProperty("uri").GetString()!)).Where(path => !path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)).ToList()
            : [];
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var unsaved = paths.Where(IsUnsaved).Select(Path.GetFileName).ToList();
        if (unsaved.Count == 0)
        {
            return edit;
        }

        VsShellUtilities.ShowMessageBox(ServiceProvider.GlobalProvider, Texts.SaveFirst(string.Join(", ", unsaved)), "PGDT", OLEMSGICON.OLEMSGICON_WARNING, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
        using var nothing = JsonDocument.Parse("null");
        return nothing.RootElement.Clone();

        static bool IsUnsaved(string path)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return VsShellUtilities.IsDocumentOpen(ServiceProvider.GlobalProvider, path, Guid.Empty, out _, out _, out var frame)
                && VsShellUtilities.GetWindowObject(frame)?.Document is Document { Saved: false };
        }
    }

    /// <summary>A script of a referenced Package is in no file. Visual Studio only opens files, so it gets a copy to read.</summary>
    private async Task<JsonElement> GivePackageScriptsAsync(JsonElement locations)
    {
        if (locations.ValueKind != JsonValueKind.Array || !locations.EnumerateArray().Any(location => IsInPackage(location.GetProperty("uri").GetString()!)))
        {
            return locations;
        }

        var result = JsonNode.Parse(locations.GetRawText())!.AsArray();
        foreach (var location in result.ToList())
        {
            var uri = location!["uri"]!.GetValue<string>();
            if (IsInPackage(uri))
            {
                if (await Rpc!.InvokeWithParameterObjectAsync<PackageScript?>("pgdt/document", new { uri }) is { Text: { } text })
                {
                    location["uri"] = new Uri(PackageScripts.Write(uri, text)).AbsoluteUri;
                }
                else
                {
                    result.Remove(location);
                }
            }
        }

        return JsonSerializer.SerializeToElement(result);

        static bool IsInPackage(string uri) => uri.StartsWith("pgdt-package:", StringComparison.Ordinal);
    }

    private sealed record PackageScript([property: JsonPropertyName("text")] string Text);

    /// <summary>In a file that the server follows, the errors are its own. In another one, they are those of the build.</summary>
    private sealed class OurErrors(ConcurrentDictionary<string, byte> files, ConditionalWeakTable<object, object> old) : IEntryFilter
    {
        public static bool IsOurs(ITableEntryHandle entry) =>
            entry.TryGetValue(StandardTableKeyNames.ErrorCode, out var code) && code is string id && id.StartsWith("PGDT", StringComparison.Ordinal);

        public static bool IsFromBuild(ITableEntryHandle entry) =>
            entry.TryGetValue(StandardTableKeyNames.ErrorSource, out var source) && source is ErrorSource.Build;

        public static object? Origin(ITableEntryHandle entry) =>
            entry.TryGetSnapshot(out var snapshot, out _) ? snapshot : entry.TryGetEntry(out var single) ? single : null;

        public bool Match(ITableEntryHandle entry) =>
            !IsOurs(entry)
            || !entry.TryGetValue(StandardTableKeyNames.DocumentName, out var document) || document is not string path
            || (IsFromBuild(entry) ? !files.ContainsKey(path) : files.ContainsKey(path) && !(Origin(entry) is { } origin && old.TryGetValue(origin, out _)));
    }
}

/// <summary>What only our server says. Visual Studio needs a method for each notification.</summary>
internal sealed class ServerNotifications
{
#pragma warning disable CA1822 // They are found on an object.
    /// <summary>The names that are left after a rename are in the log: double-click one to go there.</summary>
    [JsonRpcMethod("pgdt/renamePlaces", UseSingleObjectParameterDeserialization = true)]
    public Task OnRenamePlacesAsync(JsonElement parameters) => Output.ShowAsync();

    [JsonRpcMethod("pgdt/projectChanged", UseSingleObjectParameterDeserialization = true)]
    public void OnProjectChanged(JsonElement parameters)
    {
    }

    [JsonRpcMethod("pgdt/projectRemoved", UseSingleObjectParameterDeserialization = true)]
    public void OnProjectRemoved(JsonElement parameters)
    {
    }
#pragma warning restore CA1822
}
