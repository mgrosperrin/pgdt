using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Microsoft.VisualStudio.Threading;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements;
using PGDT.LanguageServer.Protocol;
using PGDT.Package;
using PGDT.Text;
using StreamJsonRpc;
using StreamJsonRpc.Protocol;
using LspRange = PGDT.LanguageServer.Protocol.Range;

namespace PGDT.LanguageServer;

/// <summary>
/// One client, in its language. It turns the protocol into questions for the <see cref="Workspace"/>, and Messages into
/// text: nothing below it knows a language.
/// </summary>
internal sealed partial class Session : System.IAsyncDisposable
{
    private const int MaximumSymbols = 500;

    // From the most precise to the least: a client only draws an icon.
    private static readonly Dictionary<string, int> SymbolKinds = new(StringComparer.Ordinal)
    {
        ["schema"] = 3,
        ["table"] = 23,
        ["view"] = 23,
        ["materialized-view"] = 23,
        ["column"] = 8,
        ["attribute"] = 8,
        ["function"] = 12,
        ["procedure"] = 12,
        ["aggregate"] = 12,
        ["enum"] = 10,
        ["domain"] = 5,
        ["composite-type"] = 5,
        ["range-type"] = 5,
        ["constraint"] = 20,
        ["domain-constraint"] = 20,
        ["index"] = 20,
        ["trigger"] = 24,
        ["event-trigger"] = 24,
        ["extension"] = 4,
        ["sequence"] = 16,
    };

    private static readonly string[] WatchedFiles = ["**/*.sql", "**/*.pgproj", "**/*.props", "**/*.targets", "**/global.json", "**/*.refactorlog.json", "**/*.pgpac", "**/obj/project.assets.json"];

    private readonly Workspace _workspace;
    private readonly ServerLog _log;
    private readonly JsonRpc _rpc;
    private readonly TaskCompletionSource _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _gate = new();
    private readonly Dictionary<string, Dictionary<string, LspDiagnostic[]>> _published = new(FilePath.Comparer);
    private readonly Dictionary<string, long> _versions = new(FilePath.Comparer);
    private readonly MessageCatalog _catalog = new(
        [typeof(Session).Assembly, typeof(ElementKinds).Assembly, typeof(ProjectCompilation).Assembly, typeof(Refactoring.RenameEngine).Assembly, typeof(PackageWriter).Assembly, typeof(Model).Assembly]);

    private ElementText _text;
    private WorkspaceFolder[] _folders = [];
    private bool _canWatchFiles;
    private bool _isInitialized;
    private bool _isShutDown;

    /// <summary>Starts to listen with <see cref="RunAsync"/>.</summary>
    public Session(Workspace workspace, Stream input, Stream output, ServerLog log)
    {
        (_workspace, _log) = (workspace, log);
        _text = new(_catalog, CultureInfo.InvariantCulture);
        var formatter = new SystemTextJsonFormatter { JsonSerializerOptions = ProtocolJson.Options };
        _rpc = new ServerRpc(new HeaderDelimitedMessageHandler(output, input, formatter), log)
        {
            // The changes of a document make sense in their order.
            SynchronizationContext = new NonConcurrentSynchronizationContext(sticky: false),
            CancelLocallyInvokedMethodsWhenConnectionIsClosed = true,
        };
        _rpc.AddLocalRpcTarget(this, new() { AllowNonPublicInvocation = true });
    }

    /// <summary>Answers until the client leaves.</summary>
    /// <returns>Whether it said that it would.</returns>
    public async Task<bool> RunAsync()
    {
        _workspace.Compiled += Publish;
        _workspace.ProjectChanged += OnProjectChanged;
        _workspace.ProjectRemoved += OnProjectRemoved;
        _log.Written += Show;
        _rpc.StartListening();
        try
        {
            // The standard input does not end when the client only says exit, and a read cannot be cancelled.
            await (await Task.WhenAny(_rpc.Completion, _exit.Task).ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is ConnectionLostException or IOException or JsonException or BadRpcHeaderException or OperationCanceledException or ObjectDisposedException)
        {
            _log.Write($"connection: {exception.GetType()}");
        }

        return _isShutDown;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _workspace.Compiled -= Publish;
        _workspace.ProjectChanged -= OnProjectChanged;
        _workspace.ProjectRemoved -= OnProjectRemoved;
        _log.Written -= Show;
        _rpc.Dispose();
        _workspace.CloseAll(this);
        return ValueTask.CompletedTask;
    }

    [JsonRpcMethod("initialize", UseSingleObjectParameterDeserialization = true)]
    internal InitializeResult Initialize(InitializeParams parameters)
    {
        _text = new(_catalog, FindCulture(parameters.InitializationOptions?.Locale ?? parameters.Locale));
        _folders = parameters.InitializationOptions?.Folders ?? parameters.WorkspaceFolders ?? (parameters.RootUri is { } root ? [new(root)] : []);
        _canWatchFiles = parameters.Capabilities is { ValueKind: JsonValueKind.Object } capabilities
            && capabilities.TryGetProperty("workspace", out var workspace) && workspace.ValueKind == JsonValueKind.Object
            && workspace.TryGetProperty("didChangeWatchedFiles", out var watched) && watched.ValueKind == JsonValueKind.Object
            && watched.TryGetProperty("dynamicRegistration", out var isDynamic) && isDynamic.ValueKind == JsonValueKind.True;
        _canCreateFiles = parameters.Capabilities is { ValueKind: JsonValueKind.Object } all && all.TryGetProperty("workspace", out var folder) && folder.ValueKind == JsonValueKind.Object
            && folder.TryGetProperty("workspaceEdit", out var edit) && edit.ValueKind == JsonValueKind.Object
            && edit.TryGetProperty("resourceOperations", out var operations) && operations.ValueKind == JsonValueKind.Array && operations.EnumerateArray().Any(operation => operation.ValueEquals("create"));
        _isInitialized = true;
        return new(new(), new("PGDT", PackageWriter.ToolVersion));
    }

    [JsonRpcMethod("initialized", UseSingleObjectParameterDeserialization = true)]
    internal void Initialized(JsonElement parameters)
    {
        _ = parameters;
        if (_canWatchFiles)
        {
            Send(() => _rpc.InvokeWithParameterObjectAsync("client/registerCapability", new RegistrationParams(
            [
                new("pgdt-files", "workspace/didChangeWatchedFiles", new DidChangeWatchedFilesRegistrationOptions(
                    [.. WatchedFiles.Select(pattern => new FileSystemWatcherPattern(pattern))])),
            ])));
        }

        Send(PublishKnownAsync);
        foreach (var folder in _folders.Select(folder => FilePath.FromUri(folder.Uri)).OfType<string>())
        {
            _workspace.AddFolder(folder);
        }
    }

    [JsonRpcMethod("shutdown")]
    internal object? Shutdown()
    {
        _isShutDown = true;
        return null;
    }

    [JsonRpcMethod("exit")]
    internal void Exit() => _exit.TrySetResult();

    [JsonRpcMethod("workspace/didChangeWorkspaceFolders", UseSingleObjectParameterDeserialization = true)]
    internal void ChangeFolders(DidChangeWorkspaceFoldersParams parameters)
    {
        foreach (var folder in parameters.Event.Removed.Select(folder => FilePath.FromUri(folder.Uri)).OfType<string>())
        {
            _workspace.RemoveFolder(folder);
        }

        foreach (var folder in parameters.Event.Added.Select(folder => FilePath.FromUri(folder.Uri)).OfType<string>())
        {
            _workspace.AddFolder(folder);
        }
    }

    [JsonRpcMethod("workspace/didChangeWatchedFiles", UseSingleObjectParameterDeserialization = true)]
    internal void ChangeFiles(DidChangeWatchedFilesParams parameters) => _workspace.FilesChanged(
        parameters.Changes.Select(change => (Path: FilePath.FromUri(change.Uri), Change: (FileChange)change.Type)).Where(change => change.Path is not null).Select(change => (change.Path!, change.Change)));

    [JsonRpcMethod("textDocument/didOpen", UseSingleObjectParameterDeserialization = true)]
    internal void Open(DidOpenTextDocumentParams parameters)
    {
        if (FilePath.FromUri(parameters.TextDocument.Uri) is { } path)
        {
            _documentVersions[path] = parameters.TextDocument.Version;
            _workspace.Open(path, parameters.TextDocument.Text, this);
        }
    }

    [JsonRpcMethod("textDocument/didChange", UseSingleObjectParameterDeserialization = true)]
    internal void Change(DidChangeTextDocumentParams parameters)
    {
        if (FilePath.FromUri(parameters.TextDocument.Uri) is { } path)
        {
            _documentVersions[path] = parameters.TextDocument.Version;
            _workspace.Change(path, text => parameters.ContentChanges.Aggregate(text, (current, change) => SourceText.From(change.Range is not { } range ? change.Text
                : OffsetOf(current, range.Start) is var start && Math.Max(start, OffsetOf(current, range.End)) is var end ? string.Concat(current.Text.AsSpan(0, start), change.Text, current.Text.AsSpan(end)) : "")).Text, this);
        }
    }

    [JsonRpcMethod("textDocument/didClose", UseSingleObjectParameterDeserialization = true)]
    internal void Close(DidCloseTextDocumentParams parameters)
    {
        if (FilePath.FromUri(parameters.TextDocument.Uri) is { } path)
        {
            _documentVersions.TryRemove(path, out _);
            _workspace.Close(path, this);
        }
    }

    [JsonRpcMethod("textDocument/documentSymbol", UseSingleObjectParameterDeserialization = true)]
    internal Task<DocumentSymbol[]> DocumentSymbolsAsync(DocumentParams parameters, CancellationToken cancellationToken) => AnswerAsync<DocumentSymbol[]>(parameters.TextDocument.Uri, [], (project, file) =>
    {
        var symbols = project.SymbolsOf(file);
        var here = symbols.Elements.ToDictionary(element => element.Id);

        // A trigger or a policy is where it is created, and its table can be in another file.
        return [.. symbols.Elements.Where(element => project.Model.ParentOf(element.Id) is not { } parent || !here.ContainsKey(parent.Id)).OrderBy(element => element.Origin!.Span).Select(element => ToSymbol(element, symbols.StatementOf(element)))];

        DocumentSymbol ToSymbol(Element element, TextSpan statement) => new(
            NameOf(element.Id, project.Model.ParentOf(element.Id) is not null), SymbolKindOf(element.Id), ToRange(symbols.Text, Around(statement, element.Origin!.Span)), ToRange(symbols.Text, element.Origin!.Span), _text.KindOf(element.Id),
            element.Children.Where(child => here.ContainsKey(child.Id)).OrderBy(child => child.Origin!.Span).Select(child => ToSymbol(child, child.Origin!.Span)).ToArray() is { Length: > 0 } children ? children : null);

        static TextSpan Around(TextSpan first, TextSpan second) => TextSpan.FromBounds(Math.Min(first.Start, second.Start), Math.Max(first.End, second.End));
    }, cancellationToken);

    [JsonRpcMethod("textDocument/foldingRange", UseSingleObjectParameterDeserialization = true)]
    internal Task<FoldingRange[]> FoldingRangesAsync(DocumentParams parameters, CancellationToken cancellationToken) => AnswerAsync<FoldingRange[]>(parameters.TextDocument.Uri, [], (project, file) =>
    {
        var symbols = project.SymbolsOf(file);
        return
        [
            .. symbols.Statements.Select(statement => (Span: statement, Kind: (string?)null))
                .Concat(symbols.Tokens.Where(token => token.Kind == Parsing.SqlTokenKind.StringLiteral || token.Kind == Parsing.SqlTokenKind.Comment).Select(token => (token.Span, Kind: token.Kind == Parsing.SqlTokenKind.Comment ? "comment" : null)))
                .Select(item => (Lines: symbols.Text.GetLinePositionSpan(item.Span), item.Kind)).Where(item => item.Lines.End.Line > item.Lines.Start.Line)
                .Select(item => new FoldingRange(item.Lines.Start.Line, item.Lines.End.Line, item.Kind)).DistinctBy(range => range.StartLine).OrderBy(range => range.StartLine),
        ];
    }, cancellationToken);

    [JsonRpcMethod("workspace/symbol", UseSingleObjectParameterDeserialization = true)]
    internal async Task<SymbolInformation[]> WorkspaceSymbolsAsync(WorkspaceSymbolParams parameters, CancellationToken cancellationToken)
    {
        CheckState();
        var words = parameters.Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var projects = await _workspace.AllAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. projects.SelectMany(project => project.Model.Elements.Where(element => element.Provider is null).SelectMany(element => element.SelfAndDescendants())
                    .Where(element => element is { Origin: not null, ImpliedBy: null }).Select(element => (Project: project, Element: element)))
                .Where(item => IsWanted(item.Element.Id)).OrderBy(item => item.Element.Id.Name.Parts.Length).ThenBy(item => item.Element.Id).Take(MaximumSymbols)
                .Select(item => new SymbolInformation(item.Element.Id.ToDisplay(), SymbolKindOf(item.Element.Id), LocationOf(item.Project, item.Element)!, item.Project.Name)),
        ];

        // One word at least is about the element itself: the columns of users are not wanted when only users is.
        bool IsWanted(ElementId id) => (words.Length == 0 || Array.Exists(words, word => IsAbout(id, word)))
            && Array.TrueForAll(words, word => IsAbout(id, word) || id.Name.Parts.Any(part => part.Equals(word, StringComparison.OrdinalIgnoreCase)));

        bool IsAbout(ElementId id, string word) => (word.Contains('.', StringComparison.Ordinal) ? id.ToDisplay() : id.Name.Name).Contains(word, StringComparison.OrdinalIgnoreCase)
            || id.Kind.Equals(word, StringComparison.OrdinalIgnoreCase) || _text.KindOf(id).Equals(word, StringComparison.OrdinalIgnoreCase);
    }

    [JsonRpcMethod("textDocument/definition", UseSingleObjectParameterDeserialization = true)]
    internal async Task<Location[]> DefinitionAsync(TextDocumentPositionParams parameters, CancellationToken cancellationToken)
    {
        CheckState();
        var projects = await _workspace.AllAsync(cancellationToken).ConfigureAwait(false);
        return await AnswerAsync<Location[]>(projects, parameters.TextDocument.Uri, [], (project, file) =>
            OccurrenceAt(project, file, parameters.Position) is { } found && project.Model.Find(found.Id) is { } element && DefinitionOf(projects, project, element) is { } location ? [location] : [], cancellationToken).ConfigureAwait(false);
    }

    [JsonRpcMethod("textDocument/references", UseSingleObjectParameterDeserialization = true)]
    internal async Task<Location[]> ReferencesAsync(ReferenceParams parameters, CancellationToken cancellationToken)
    {
        CheckState();
        var projects = await _workspace.AllAsync(cancellationToken).ConfigureAwait(false);
        return await AnswerAsync<Location[]>(projects, parameters.TextDocument.Uri, [], (project, file) =>
        {
            if (OccurrenceAt(project, file, parameters.Position) is not { } found || OwnerOf(project, found.Id) is not { } owner)
            {
                return [];
            }

            return
            [
                .. projects.Where(other => OwnerOf(other, found.Id) == owner).SelectMany(other => other.FilesAbout(found.Id).SelectMany(path =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var symbols = other.SymbolsOf(path);
                    return symbols.Occurrences.Where(occurrence => occurrence.Id.Equals(found.Id) && (parameters.Context?.IncludeDeclaration != false || !occurrence.IsDefinition))
                        .Select(occurrence => new Location(FilePath.ToUri(other.FullPathOf(path)), ToRange(symbols.Text, occurrence.Span)));
                })).Distinct(),
            ];
        }, cancellationToken).ConfigureAwait(false);

        // The same name can be something else in a project that has nothing to do with this one.
        static string? OwnerOf(ProjectSnapshot project, ElementId id) => project.Model.Find(project.Model.TopLevelOf(id)) is { } element ? element.Provider?.Name ?? project.Name : null;
    }

    [JsonRpcMethod("textDocument/hover", UseSingleObjectParameterDeserialization = true)]
    internal Task<Hover?> HoverAsync(TextDocumentPositionParams parameters, CancellationToken cancellationToken) => AnswerAsync<Hover?>(parameters.TextDocument.Uri, null, (project, file) =>
    {
        var symbols = project.SymbolsOf(file);
        if (OccurrenceAt(project, file, parameters.Position) is { } found && project.Model.Find(found.Id) is { } element)
        {
            return new(new("markdown", _text.Describe(project, element)), ToRange(symbols.Text, found.Span));
        }

        var index = symbols.Tokens.IndexAt(OffsetOf(symbols.Text, parameters.Position));
        if (FileSymbols.NameAt(symbols.Tokens, index) is not { } name)
        {
            return null;
        }

        var schema = symbols.Tokens.IsSymbol(index - 1, ".") ? FileSymbols.NameAt(symbols.Tokens, index - 2) ?? "" : null;
        return _text.DescribeBuiltIn(project.Manifest.Options.PostgresVersion, name, schema, symbols.Tokens.IsSymbol(index + 1, "(")) is { } text
            ? new(new("markdown", text), ToRange(symbols.Text, symbols.Tokens[index].Span)) : null;
    }, cancellationToken);

    [JsonRpcMethod("pgdt/projects")]
    internal ProjectList Projects()
    {
        CheckState();
        return new(PgdtProtocol.Version, [.. _workspace.Projects.Select(ToInfo)]);
    }

    [JsonRpcMethod("pgdt/projectModel", UseSingleObjectParameterDeserialization = true)]
    internal async Task<ProjectModelResult> ProjectModelAsync(ProjectParams parameters, CancellationToken cancellationToken)
    {
        var project = await FindProjectAsync(parameters.Project, cancellationToken).ConfigureAwait(false);
        var others = await _workspace.AllAsync(cancellationToken).ConfigureAwait(false);
        var elements = project.Model.Elements.Where(element => element is { Provider: null, ImpliedBy: null } && element.Id.Kind != "schema");
        var schemas = elements.GroupBy(element => ElementKinds.All.Get(element.Id.Kind).SchemaOf(element.Id)).ToDictionary(group => group.Key ?? "", group => group.ToArray(), StringComparer.Ordinal);

        // An empty schema is there too.
        foreach (var schema in project.Model.OfKind("schema").Where(schema => schema.Provider is null))
        {
            schemas.TryAdd(schema.Id.Name.Name, []);
        }

        return new(InfoOf(project),
        [
            .. schemas.OrderBy(schema => schema.Key, StringComparer.Ordinal).Select(schema => new SchemaNode(schema.Key.Length == 0 ? null : schema.Key, schema.Key.Length == 0 ? _text.Text(LanguageServerMessages.TreeNoSchema()) : schema.Key,
                [.. schema.Value.GroupBy(element => element.Id.Kind).OrderBy(kind => kind.Key, StringComparer.Ordinal).Select(kind => new KindNode(KindOf(kind.First().Id), [.. kind.OrderBy(element => element.Id).Select(ToNode)]))])),
        ],
        [.. project.Loaded.References.Select(ToReference)]);

        ElementNode ToNode(Element element) => new(element.Id.ToString(), NameOf(element.Id, isPart: true), KindOf(element.Id), LocationOf(project, element),
            element.Children.Where(child => child.ImpliedBy is null).Select(ToNode).ToArray() is { Length: > 0 } children ? children : null);

        ReferenceNode ToReference(PackageReference reference)
        {
            if (reference.Kind == PackageReferenceKind.Extension)
            {
                return new(new("extension", _text.Text(LanguageServerMessages.ReferenceExtension())), reference.Name, reference.Version, null, null, null, null);
            }

            var other = others.FirstOrDefault(other => other.Name == reference.Name && other.Path != project.Path);
            return new(new("package", _text.Text(LanguageServerMessages.ReferencePackage())), reference.Name, reference.Version,
                reference.Mode == PackageReferenceMode.Merge ? new("merge", _text.Text(LanguageServerMessages.ReferenceMerge())) : new("external", _text.Text(LanguageServerMessages.ReferenceExternal())),
                reference.NuGetId is not null ? new("nuget", _text.Text(LanguageServerMessages.SourceNuGet()))
                    : other is not null ? new("project", _text.Text(LanguageServerMessages.SourceProject())) : new("file", _text.Text(LanguageServerMessages.SourceFile())),
                reference.NuGetId, other is null ? null : FilePath.ToUri(other.Path));
        }
    }

    [JsonRpcMethod("pgdt/buildStatus", UseSingleObjectParameterDeserialization = true)]
    internal async Task<BuildStatus> BuildStatusAsync(ProjectParams parameters, CancellationToken cancellationToken)
    {
        var project = await FindProjectAsync(parameters.Project, cancellationToken).ConfigureAwait(false);
        var output = new FileInfo(project.Manifest.OutputPath);
        var inputs = project.Compilation.Paths.Concat(project.Manifest.RefactorlogPaths).Select(project.FullPathOf).Append(project.Path);
        return new(InfoOf(project), project.Diagnostics.Count(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), project.Diagnostics.Count(diagnostic => diagnostic.Severity == DiagnosticSeverity.Warning),
            output.Exists ? output.FullName : null, output.Exists && !_workspace.HasUnsavedText(project) && inputs.All(path => File.GetLastWriteTimeUtc(path) <= output.LastWriteTimeUtc), project.Manifest.Options.PostgresVersion);
    }

    [JsonRpcMethod("pgdt/elementScript", UseSingleObjectParameterDeserialization = true)]
    internal async Task<ElementScript?> ElementScriptAsync(ElementParams parameters, CancellationToken cancellationToken)
    {
        var project = await FindProjectAsync(parameters.Project, cancellationToken).ConfigureAwait(false);
        return ElementId.TryParse(parameters.Element, out var id) && project.Model.Find(project.Model.TopLevelOf(id)) is { } element ? new(ElementText.ScriptOf(project, element)) : null;
    }

    [JsonRpcMethod("pgdt/document", UseSingleObjectParameterDeserialization = true)]
    internal async Task<PackageDocument?> DocumentAsync(PackageDocumentParams parameters, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(parameters.Uri, UriKind.Absolute, out var uri) || uri.Scheme != PgdtProtocol.PackageScheme || uri.AbsolutePath.Split('/', 3) is not [_, var package, var file])
        {
            return null;
        }

        // Only what a project references: a client cannot ask for any file.
        (package, file) = (Uri.UnescapeDataString(package), Uri.UnescapeDataString(file));
        var projects = await _workspace.AllAsync(cancellationToken).ConfigureAwait(false);
        return projects.SelectMany(project => project.Manifest.PackagePaths).Distinct(FilePath.Comparer).Select(path => ReadScript(path, package, file)).FirstOrDefault(text => text is not null) is { } text ? new(text) : null;
    }

    private static string? ReadScript(string path, string package, string file)
    {
        try
        {
            using var reader = PackageReader.Open(File.OpenRead(path));
            return reader.Manifest.Name == package && reader.ReadScripts().FirstOrDefault(script => script.Path == file) is { } script ? SourceText.FromBytes(script.Content.Span).Text : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidPackageException or InvalidSourceEncodingException)
        {
            return null;
        }
    }

    /// <summary>The place of an element, in a file or in a Package.</summary>
    private static Location? DefinitionOf(ImmutableArray<ProjectSnapshot> projects, ProjectSnapshot project, Element element)
    {
        var provider = project.Model.Find(project.Model.TopLevelOf(element.Id))?.Provider;
        if (provider is null)
        {
            // What comes with something else is where that is.
            for (var current = element; current is not null; current = current.ImpliedBy is { } origin ? project.Model.Find(origin) : null)
            {
                if (LocationOf(project, current) is { } own)
                {
                    return own;
                }
            }

            return null;
        }

        if (provider.Kind != ElementProviderKind.Reference)
        {
            return null;
        }

        if (projects.FirstOrDefault(other => other.Name == provider.Name && other != project) is { } home && home.Model.Find(element.Id) is { } live)
        {
            return DefinitionOf(projects, home, live);
        }

        return element.Origin is not { } place ? null
            : new($"{PgdtProtocol.PackageScheme}:/{Uri.EscapeDataString(provider.Name)}/{string.Join('/', place.Path.Split('/').Select(Uri.EscapeDataString))}", ToRange(place.Lines));
    }

    private static Location? LocationOf(ProjectSnapshot project, Element element) => element.Origin is { } origin ? new(FilePath.ToUri(project.FullPathOf(origin.Path)), ToRange(origin.Lines)) : null;

    private static Occurrence? OccurrenceAt(ProjectSnapshot project, string file, Position position)
    {
        var symbols = project.SymbolsOf(file);
        return symbols.At(OffsetOf(symbols.Text, position));
    }

    private static int OffsetOf(SourceText text, Position position)
    {
        // A client can be one line ahead.
        if (position.Line >= text.LineCount)
        {
            return text.Length;
        }

        var line = text.GetLineSpan(Math.Max(position.Line, 0));
        return Math.Clamp(line.Start + Math.Max(position.Character, 0), line.Start, line.End);
    }

    private static LspRange ToRange(SourceText text, TextSpan span) => ToRange(text.GetLinePositionSpan(span));

    private static LspRange ToRange(LinePositionSpan span) => new(new(span.Start.Line, span.Start.Character), new(span.End.Line, span.End.Character));

    private static int SymbolKindOf(ElementId id) => SymbolKinds.GetValueOrDefault(id.Kind, 19);

    private static string NameOf(ElementId id, bool isPart) => isPart ? SqlIdentifier.ToDisplay(id.Name.Name) + (id.Signature is null ? "" : $"({id.Signature})") : id.ToDisplay();

    private static CultureInfo FindCulture(string? tag)
    {
        try
        {
            return string.IsNullOrEmpty(tag) ? CultureInfo.InvariantCulture
                : tag.Equals(PseudoLocale.Culture.Name, StringComparison.OrdinalIgnoreCase) ? PseudoLocale.Culture : CultureInfo.GetCultureInfo(tag);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    private Labeled KindOf(ElementId id) => new(id.Kind, _text.KindOf(id));

    private ProjectInfo InfoOf(ProjectSnapshot project) => ToInfo(_workspace.Projects.FirstOrDefault(known => known.Path == project.Path) ?? new(project.Path, project.Name, ProjectState.Ready, null));

    private ProjectInfo ToInfo(ProjectSummary project) => new(FilePath.ToUri(project.Path), project.Name, project.State switch
    {
        ProjectState.Loading => new("loading", _text.Text(LanguageServerMessages.StateLoading())),
        ProjectState.Ready => new("ready", _text.Text(LanguageServerMessages.StateReady())),
        _ => new("failed", _text.Text(LanguageServerMessages.StateFailed())),
    });

    private async Task<ProjectSnapshot> FindProjectAsync(string uri, CancellationToken cancellationToken)
    {
        CheckState();
        return (FilePath.FromUri(uri) is { } path ? await _workspace.FindAsync(path, cancellationToken).ConfigureAwait(false) : null)
            ?? throw new LocalRpcException("No such project, or it cannot be read") { ErrorCode = -32803 };
    }

    /// <summary>Answers a question about a file. A file that no project has gets the answer of an empty one.</summary>
    private async Task<T> AnswerAsync<T>(string uri, T nothing, Func<ProjectSnapshot, string, T> answer, CancellationToken cancellationToken)
    {
        CheckState();
        return await AnswerAsync(await _workspace.AllAsync(cancellationToken).ConfigureAwait(false), uri, nothing, answer, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<T> AnswerAsync<T>(ImmutableArray<ProjectSnapshot> projects, string uri, T nothing, Func<ProjectSnapshot, string, T> answer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return FilePath.FromUri(uri) is { } path && projects.FirstOrDefault(project => project.FileOf(path) is not null) is { } project
            ? await Task.Run(() => answer(project, project.FileOf(path)!), cancellationToken).ConfigureAwait(false) : nothing;
    }

    private void CheckState()
    {
        if (!_isInitialized || _isShutDown)
        {
            throw new LocalRpcException(_isShutDown ? "The server is shut down" : "The server is not initialized") { ErrorCode = _isShutDown ? -32600 : -32002 };
        }
    }

    /// <summary>What another session already computed.</summary>
    private async Task PublishKnownAsync()
    {
        foreach (var project in _workspace.Projects)
        {
            OnProjectChanged(project);
            if (project.State == ProjectState.Ready && await _workspace.FindAsync(project.Path, CancellationToken.None).ConfigureAwait(false) is { } snapshot)
            {
                Publish(snapshot);
            }
        }
    }

    private void Publish(ProjectSnapshot project) => Publish(project.Path, project.Diagnostics
        .GroupBy(diagnostic => diagnostic.Location is { } location ? project.FullPathOf(location.Path) : project.Path, FilePath.Comparer)
        .ToDictionary(file => file.Key, file => file.Select(ToLsp).ToArray(), FilePath.Comparer), project.Version);

    /// <summary>Sends the Diagnostics of the files where they changed, together with those of the other projects.</summary>
    /// <param name="project">The project.</param>
    /// <param name="files">Its Diagnostics by file.</param>
    /// <param name="version">Which snapshot they come from, or nothing for news about the project itself.</param>
    private void Publish(string project, Dictionary<string, LspDiagnostic[]> files, long? version = null)
    {
        if (!_isInitialized)
        {
            return;
        }

        lock (_gate)
        {
            // Several threads compute: an older result can come last, or after the end of the project.
            if (version is not null && (version < _versions.GetValueOrDefault(project) || !_workspace.Has(project)))
            {
                return;
            }

            _versions[project] = version ?? _versions.GetValueOrDefault(project);
            var before = _published.GetValueOrDefault(project) ?? new(FilePath.Comparer);
            _published[project] = files;
            foreach (var path in before.Keys.Union(files.Keys, FilePath.Comparer))
            {
                var (old, now) = (before.GetValueOrDefault(path) ?? [], files.GetValueOrDefault(path) ?? []);
                if (JsonSerializer.Serialize(old, ProtocolJson.Options) != JsonSerializer.Serialize(now, ProtocolJson.Options))
                {
                    LspDiagnostic[] all = [.. _published.Values.SelectMany(other => other.GetValueOrDefault(path) ?? []).DistinctBy(item => (item.Range, item.Code, item.Message))];
                    Notify("textDocument/publishDiagnostics", new PublishDiagnosticsParams(FilePath.ToUri(path), all));
                }
            }
        }
    }

    private LspDiagnostic ToLsp(Diagnostic diagnostic) => new(
        diagnostic.Location is { } location ? ToRange(location.Lines) : new(new(0, 0), new(0, 0)),
        diagnostic.Severity switch { DiagnosticSeverity.Error => 1, DiagnosticSeverity.Warning => 2, _ => 3 },
        diagnostic.Code, new(diagnostic.Descriptor.HelpLink.ToString()), "pgdt", _text.Text(diagnostic.Message),
        new(diagnostic.Message.Id, diagnostic.Message.Arguments.ToDictionary(argument => argument.Name, argument => argument.Value.Message is { } nested ? _text.Text(nested) : argument.Value.ToString()!)));

    private void OnProjectChanged(ProjectSummary project)
    {
        if (_isInitialized)
        {
            Notify("pgdt/projectChanged", ToInfo(project));
            if (project is { State: ProjectState.Failed, Problem: { } problem })
            {
                Publish(project.Path, new(FilePath.Comparer) { [project.Path] = [ToLsp(new(Workspace.UnreadableProject, null, LanguageServerMessages.PGDT0030(problem)))] });
            }
        }
    }

    private void OnProjectRemoved(string project)
    {
        Publish(project, new(FilePath.Comparer));
        lock (_gate)
        {
            _published.Remove(project);
            _versions.Remove(project);
        }

        Notify("pgdt/projectRemoved", new ProjectParams(FilePath.ToUri(project)));
    }

    /// <summary>Shows a line of the log in the output channel of the client.</summary>
    private void Show(string text)
    {
        if (_isInitialized)
        {
            Notify("window/logMessage", new LogMessageParams(4, text));
        }
    }

    private void Notify(string method, object parameters) => Send(() => _rpc.NotifyWithParameterObjectAsync(method, parameters));

    /// <summary>Starts something whose end nobody waits for. A client that left is not a problem.</summary>
    private void Send(Func<Task> action)
    {
        _ = SendAsync();

        async Task SendAsync()
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is ConnectionLostException or ObjectDisposedException or OperationCanceledException or IOException)
            {
                // The client left.
            }
            catch (Exception exception) when (exception is RemoteRpcException or InvalidOperationException)
            {
                _log.Write($"client: {exception.GetType()}");
            }
        }
    }

    /// <summary>A request that fails gets an answer, and the log says why. The text of the exception could quote a script.</summary>
    private sealed class ServerRpc(IJsonRpcMessageHandler handler, ServerLog log) : JsonRpc(handler)
    {
        protected override JsonRpcError.ErrorDetail CreateErrorDetails(JsonRpcRequest request, Exception exception)
        {
            var details = base.CreateErrorDetails(request, exception);
            if (exception is LocalRpcException or OperationCanceledException)
            {
                return details;
            }

            log.Write($"{request.Method}: {exception.GetType()}{Environment.NewLine}{exception.StackTrace}");
            return new() { Code = JsonRpcErrorCode.InternalError, Message = exception.GetType().ToString() };
        }
    }
}
