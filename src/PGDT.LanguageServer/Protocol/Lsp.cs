using System.Text.Json;
using System.Text.Json.Serialization;

namespace PGDT.LanguageServer.Protocol;

// The part of the Language Server Protocol 3.17 that PGDT uses. The names are those of the specification, in camelCase
// in JSON. What a client sends and nobody reads is not here.

internal sealed record Position(int Line, int Character);

internal sealed record Range(Position Start, Position End);

internal sealed record Location(string Uri, Range Range);

internal sealed record WorkspaceFolder(string Uri, string? Name = null);

internal sealed record InitializeParams
{
    public string? RootUri { get; init; }

    public WorkspaceFolder[]? WorkspaceFolders { get; init; }

    public string? Locale { get; init; }

    public JsonElement? Capabilities { get; init; }
}

internal sealed record InitializeResult(ServerCapabilities Capabilities, ServerInfo ServerInfo);

internal sealed record ServerInfo(string Name, string Version);

internal sealed record ServerCapabilities
{
    public TextDocumentSyncOptions TextDocumentSync { get; init; } = new(true, 2);

    public bool DocumentSymbolProvider { get; init; } = true;

    public bool WorkspaceSymbolProvider { get; init; } = true;

    public bool DefinitionProvider { get; init; } = true;

    public bool ReferencesProvider { get; init; } = true;

    public bool HoverProvider { get; init; } = true;

    public bool FoldingRangeProvider { get; init; } = true;

    public WorkspaceCapabilities Workspace { get; init; } = new(new(true, true));

    /// <summary>What only PGDT has: see docs/agents/language-server.md.</summary>
    public ExperimentalCapabilities Experimental { get; init; } = new(PgdtProtocol.Version);
}

internal sealed record TextDocumentSyncOptions(bool OpenClose, int Change);

internal sealed record WorkspaceCapabilities(WorkspaceFoldersOptions WorkspaceFolders);

internal sealed record WorkspaceFoldersOptions(bool Supported, bool ChangeNotifications);

internal sealed record ExperimentalCapabilities(int PgdtProtocolVersion);

internal sealed record TextDocumentItem(string Uri, string Text, int Version = 0, string? LanguageId = null);

internal sealed record TextDocumentIdentifier(string Uri);

internal sealed record VersionedTextDocumentIdentifier(string Uri, int Version = 0);

internal sealed record DidOpenTextDocumentParams(TextDocumentItem TextDocument);

internal sealed record DidChangeTextDocumentParams(VersionedTextDocumentIdentifier TextDocument, TextDocumentContentChangeEvent[] ContentChanges);

/// <summary>Without a range, the text is the whole document.</summary>
internal sealed record TextDocumentContentChangeEvent(string Text, Range? Range = null);

internal sealed record DidCloseTextDocumentParams(TextDocumentIdentifier TextDocument);

internal sealed record DidChangeWatchedFilesParams(FileEvent[] Changes);

/// <summary>1: created, 2: changed, 3: deleted.</summary>
internal sealed record FileEvent(string Uri, int Type);

internal sealed record DidChangeWorkspaceFoldersParams(WorkspaceFoldersChangeEvent Event);

internal sealed record WorkspaceFoldersChangeEvent(WorkspaceFolder[] Added, WorkspaceFolder[] Removed);

internal sealed record DocumentParams(TextDocumentIdentifier TextDocument);

internal sealed record TextDocumentPositionParams(TextDocumentIdentifier TextDocument, Position Position);

internal sealed record ReferenceParams(TextDocumentIdentifier TextDocument, Position Position, ReferenceContext? Context = null);

internal sealed record ReferenceContext(bool IncludeDeclaration);

internal sealed record WorkspaceSymbolParams(string Query);

internal sealed record PublishDiagnosticsParams(string Uri, LspDiagnostic[] Diagnostics, int? Version = null);

internal sealed record LspDiagnostic(Range Range, int Severity, string Code, CodeDescription CodeDescription, string Source, string Message, DiagnosticData Data);

internal sealed record CodeDescription(string Href);

/// <summary>The same in all languages.</summary>
internal sealed record DiagnosticData(string MessageId, IReadOnlyDictionary<string, string> Arguments);

internal sealed record DocumentSymbol(string Name, int Kind, Range Range, Range SelectionRange, string? Detail = null, DocumentSymbol[]? Children = null);

internal sealed record SymbolInformation(string Name, int Kind, Location Location, string? ContainerName = null);

internal sealed record Hover(MarkupContent Contents, Range? Range = null);

internal sealed record MarkupContent(string Kind, string Value);

internal sealed record FoldingRange(int StartLine, int EndLine, string? Kind = null);

internal sealed record RegistrationParams(Registration[] Registrations);

internal sealed record Registration(string Id, string Method, object? RegisterOptions = null);

internal sealed record DidChangeWatchedFilesRegistrationOptions(FileSystemWatcherPattern[] Watchers);

internal sealed record FileSystemWatcherPattern(string GlobPattern);

internal sealed record LogMessageParams(int Type, string Message);

/// <summary>How the protocol is written in JSON.</summary>
internal static class ProtocolJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
