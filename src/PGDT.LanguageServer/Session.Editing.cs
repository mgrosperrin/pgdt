using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Refactoring;
using PGDT.Elements;
using PGDT.LanguageServer.Editing;
using PGDT.LanguageServer.Protocol;
using PGDT.Parsing;
using PGDT.Refactoring;
using PGDT.Text;
using StreamJsonRpc;
using TextEdit = PGDT.LanguageServer.Protocol.TextEdit;

namespace PGDT.LanguageServer;

/// <content>What helps to write.</content>
internal sealed partial class Session
{
    /// <summary>More than nobody reads: the client asks again when the user goes on.</summary>
    private const int MaximumProposals = 200;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _documentVersions = new(FilePath.Comparer);
    private bool _canCreateFiles;

    [JsonRpcMethod("textDocument/completion", UseSingleObjectParameterDeserialization = true)]
    internal Task<CompletionList> CompletionAsync(TextDocumentPositionParams parameters, CancellationToken cancellationToken) => HelpAsync<CompletionList>(parameters, new(false, []), (project, file, text, offset) =>
    {
        if (Cursor.Find(text, offset) is not { } cursor)
        {
            return new(false, []);
        }

        var proposals = new Completer(project, file, cursor).Find()
            .OrderBy(proposal => !proposal.Name.StartsWith(cursor.Prefix, StringComparison.OrdinalIgnoreCase)).ThenBy(proposal => proposal.Rank).ThenBy(proposal => proposal.Order).ThenBy(proposal => proposal.Name, StringComparer.OrdinalIgnoreCase).Take(MaximumProposals + 1).ToArray();
        var range = ToRange(text, cursor.Word);
        var uri = FilePath.ToUri(project.Path);
        return new(proposals.Length > MaximumProposals, [.. proposals.Take(MaximumProposals).Select((proposal, index) => new CompletionItem(
            proposal.Text, proposal.Kind, new(range, proposal.Text), index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture), cursor.IsQuoted ? $"\"{proposal.Name}" : proposal.Name,
            proposal.Id is { } id ? new(uri, id.ToString()) : proposal.IsBuiltIn ? new(uri, BuiltIn: proposal.Name) : null))]);
    }, cancellationToken);

    [JsonRpcMethod("completionItem/resolve", UseSingleObjectParameterDeserialization = true)]
    internal async Task<CompletionItem> ResolveCompletionAsync(CompletionItem item, CancellationToken cancellationToken)
    {
        CheckState();
        if (item.Data is not { } data || FilePath.FromUri(data.Project) is not { } path || await _workspace.FindAsync(path, cancellationToken).ConfigureAwait(false) is not { } project)
        {
            return item;
        }

        if (data.BuiltIn is { } builtIn)
        {
            return _text.DescribeBuiltIn(project.Manifest.Options.PostgresVersion, builtIn, null, item.Kind == 3) is { } known ? item with { Documentation = new("markdown", known) } : item;
        }

        return ElementId.TryParse(data.Element ?? "", out var id) && project.Model.Find(id) is { } element
            ? item with { Detail = _text.KindOf(id), Documentation = new("markdown", _text.Describe(project, element)) } : item;
    }

    [JsonRpcMethod("textDocument/signatureHelp", UseSingleObjectParameterDeserialization = true)]
    internal Task<SignatureHelp?> SignatureHelpAsync(TextDocumentPositionParams parameters, CancellationToken cancellationToken) => HelpAsync<SignatureHelp?>(parameters, null, (project, _, text, offset) =>
        Cursor.Find(text, offset) is { } cursor ? SignatureFinder.Find(project, cursor) : null, cancellationToken);

    [JsonRpcMethod("textDocument/prepareRename", UseSingleObjectParameterDeserialization = true)]
    internal Task<PrepareRenameResult?> PrepareRenameAsync(TextDocumentPositionParams parameters, CancellationToken cancellationToken) => AnswerAsync<PrepareRenameResult?>(parameters.TextDocument.Uri, null, (project, file) =>
    {
        var symbols = project.SymbolsOf(file);
        return OccurrenceAt(project, file, parameters.Position) is { } found && project.Model.Find(project.Model.TopLevelOf(found.Id)) is { Provider: null } && ElementKinds.All.FindRenamer(found.Id.Kind) is not null
            ? new(ToRange(symbols.Text, found.Span), symbols.Text.GetText(found.Span)) : null;
    }, cancellationToken);

    [JsonRpcMethod("textDocument/rename", UseSingleObjectParameterDeserialization = true)]
    internal async Task<WorkspaceEdit> RenameAsync(RenameParams parameters, CancellationToken cancellationToken)
    {
        CheckState();
        var versions = _documentVersions.ToImmutableDictionary(FilePath.Comparer);
        var projects = await _workspace.AllAsync(cancellationToken).ConfigureAwait(false);
        return await AnswerAsync(projects, parameters.TextDocument.Uri, null, (project, file) => Rename(projects, project, file, parameters, versions, cancellationToken), cancellationToken).ConfigureAwait(false) ?? throw Refuse(LanguageServerMessages.RenameNothing());
    }

    [JsonRpcMethod("textDocument/codeAction", UseSingleObjectParameterDeserialization = true)]
    internal Task<CodeAction[]> CodeActionsAsync(CodeActionParams parameters, CancellationToken cancellationToken)
    {
        var versions = _documentVersions.ToImmutableDictionary(FilePath.Comparer);
        return AnswerAsync<CodeAction[]>(parameters.TextDocument.Uri, [], (project, file) =>
        {
            var symbols = project.SymbolsOf(file);
            var start = OffsetOf(symbols.Text, parameters.Range.Start);
            var projectText = _workspace.TextOf(project.Path, this) ?? SourceText.From("");
            return
            [
                .. new ActionFinder(project, file, projectText.Text).Find(TextSpan.FromBounds(start, Math.Max(start, OffsetOf(symbols.Text, parameters.Range.End))))
                    .Select(action => (Action: action, Kind: action.Diagnostic is null ? "refactor.rewrite" : "quickfix"))
                    .Where(item => (_canCreateFiles || item.Action.NewFiles.IsEmpty) && (parameters.Context?.Only is not { Length: > 0 } only || only.Any(kind => item.Kind == kind || item.Kind.StartsWith(kind + ".", StringComparison.Ordinal))))
                    .Select(item => new CodeAction(
                        _text.Text(item.Action.Title), item.Kind,
                        item.Action.Disabled is null ? new([.. item.Action.NewFiles.SelectMany(added => Create(added.Path, added.Text)),
                            .. item.Action.Changes.GroupBy(change => change.Path).Select(changes => ChangeOf(changes.Key, changes.Key == project.Path ? projectText : symbols.Text, changes.Select(change => (change.Span, change.Text)), versions))]) : null,
                        item.Action.Diagnostic is { } diagnostic ? [ToLsp(diagnostic)] : null, item.Action.IsPreferred ? true : null, item.Action.Disabled is { } reason ? new(_text.Text(reason)) : null)),
            ];
        }, cancellationToken);
    }

    private WorkspaceEdit Rename(ImmutableArray<ProjectSnapshot> projects, ProjectSnapshot project, string file, RenameParams parameters, ImmutableDictionary<string, int> versions, CancellationToken cancellationToken)
    {
        if (OccurrenceAt(project, file, parameters.Position) is not { Id: var from })
        {
            throw Refuse(LanguageServerMessages.RenameNothing());
        }

        // The name is SQL, as in the script: Users is users.
        var typed = parameters.NewName.Trim();
        var tokens = PostgresSqlParser.Instance.Scan(SourceText.From(typed));
        if (tokens.Count != 1 || FileSymbols.NameAt(tokens, 0) is not { Length: > 0 } name)
        {
            throw Refuse(LanguageServerMessages.RenameName(SqlIdentifier.Quote(typed)));
        }

        var to = new ElementId(from.Kind, from.Name.Qualifier?.Append(name) ?? new(name), from.Signature);
        if (from.Equals(to))
        {
            return new([]);
        }

        var others = project.Loaded.PreDeploymentScripts.Concat(project.Loaded.PostDeploymentScripts).Select(script => KeyValuePair.Create(script.Path, SourceText.FromBytes(script.Content.Span)));
        var result = RenameEngine.Rename(ElementKinds.All, project.Compilation, from, to, others, cancellationToken);
        if (result.HasErrors)
        {
            throw Refuse(result.Diagnostics.First(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Message);
        }

        var changes = new List<object>(LogChanges(project, result, versions));
        foreach (var edits in result.Edits.GroupBy(edit => edit.Path))
        {
            var path = project.FullPathOf(edits.Key);
            var text = project.Compilation.GetText(edits.Key)!;
            if (_workspace.TextOf(path, this)?.Text != text.Text)
            {
                // The user went on: these places are not right any more.
                throw new LocalRpcException("The content changed") { ErrorCode = -32801 };
            }

            changes.Add(ChangeOf(path, text, edits.Select(edit => (edit.Span, edit.NewText)), versions));
        }

        ShowPlaces(from,
        [
            .. result.Diagnostics.Where(diagnostic => diagnostic.Location is not null).Select(diagnostic => new Location(FilePath.ToUri(project.FullPathOf(diagnostic.Location!.Path)), ToRange(diagnostic.Location.Lines))),

            // Each project has its own names, but the others of the workspace use this one.
            .. projects.Where(other => other != project && other.Model.Find(other.Model.TopLevelOf(from))?.Provider?.Name == project.Name).SelectMany(other => other.FilesAbout(from).SelectMany(path =>
                other.SymbolsOf(path).Occurrences.Where(occurrence => occurrence.Id.Equals(from)).Select(occurrence => new Location(FilePath.ToUri(other.FullPathOf(path)), ToRange(other.SymbolsOf(path).Text, occurrence.Span))))),
        ]);
        return new([.. changes]);
    }

    /// <summary>What a rename adds to the Refactorlog, so that a deployment renames too.</summary>
    private object[] LogChanges(ProjectSnapshot project, RenameResult result, ImmutableDictionary<string, int> versions)
    {
        var known = project.Manifest.RefactorlogPaths;
        var path = Path.GetFullPath(known.IsEmpty ? $"{project.Name}.refactorlog.json" : known[0], project.Manifest.Directory);
        var before = _workspace.TextOf(path, this);
        if (before is not null && known.IsEmpty)
        {
            throw Refuse(LanguageServerMessages.RenameLogNotListed(path));
        }

        if (before is null && !_canCreateFiles)
        {
            throw Refuse(LanguageServerMessages.RenameNoNewFile(path));
        }

        var existing = Refactorlog.Empty;
        if (before is not null)
        {
            existing = Refactorlog.Read(System.Text.Encoding.UTF8.GetBytes(before.Text), path, new()) ?? throw Refuse(LanguageServerMessages.RenameLogUnreadable(path));
        }

        // The operations of one rename have the same time: their order in the file is the one to follow.
        var operations = result.Renames.Select(item => RefactorOperation.Create(item.From, item.To, TimeProvider.System)).ToArray();
        var text = System.Text.Encoding.UTF8.GetString(Refactorlog.Merge([existing, Refactorlog.Create(operations.Select(operation => operation with { Time = operations[0].Time }))]).Write());
        return before is null ? Create(path, text) : [ChangeOf(path, before, [(new(0, before.Length), text)], versions)];
    }

    /// <summary>Tells the user where the old name still is, for a person to decide.</summary>
    private void ShowPlaces(ElementId from, Location[] places)
    {
        if (places.Length == 0)
        {
            return;
        }

        Notify("window/showMessage", new ShowMessageParams(2, _text.Text(LanguageServerMessages.RenameReview(from, places.Length))));
        foreach (var place in places)
        {
            Notify("window/logMessage", new LogMessageParams(3, _text.Text(LanguageServerMessages.RenamePlace($"{FilePath.FromUri(place.Uri)}({place.Range.Start.Line + 1},{place.Range.Start.Character + 1})"))));
        }

        Notify("pgdt/renamePlaces", new RenamePlaces(from.ToString(), places));
    }

    private static object[] Create(string path, string text) =>
        [new CreateFile(FilePath.ToUri(path)), new TextDocumentEdit(new(FilePath.ToUri(path), null), [new(new(new(0, 0), new(0, 0)), text)])];

    private static TextDocumentEdit ChangeOf(string path, SourceText text, IEnumerable<(TextSpan Span, string Text)> changes, ImmutableDictionary<string, int> versions) =>
        new(new(FilePath.ToUri(path), versions.TryGetValue(path, out var version) ? version : null), [.. changes.Select(change => new TextEdit(ToRange(text, change.Span), change.Text))]);

    /// <summary>An answer that the editor shows to the user.</summary>
    private LocalRpcException Refuse(Message reason) => new(_text.Text(reason)) { ErrorCode = -32803 };

    /// <summary>Answers about a text that is not finished, with what is known of the project.</summary>
    private async Task<T> HelpAsync<T>(TextDocumentPositionParams parameters, T nothing, Func<ProjectSnapshot, string, SourceText, int, T> answer, CancellationToken cancellationToken)
    {
        CheckState();
        if (FilePath.FromUri(parameters.TextDocument.Uri) is not { } path || await _workspace.LatestAsync(path, cancellationToken).ConfigureAwait(false) is not var (project, file, text))
        {
            return nothing;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(() => answer(project, file, text, OffsetOf(text, parameters.Position)), cancellationToken).ConfigureAwait(false);
    }
}
