using System.Collections.Concurrent;
using System.ComponentModel.Composition;
using System.Text.Json;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;

namespace PGDT.VisualStudio.Editor;

/// <summary>
/// The parts of a script that fold. The server finds them, and Visual Studio knows when to ask. But its own code for them
/// fails, with an error that a person sees, when a script that is open changes on the disk: it mixes the old text and the
/// new one. So <see cref="ServerMessages"/> gives the answers to this class.
/// </summary>
internal sealed class ScriptFolds : ITagger<IStructureTag>
{
    private static readonly ConcurrentDictionary<string, ScriptFolds> Open = new(StringComparer.OrdinalIgnoreCase);
    // What a person sees of a fold that is closed. The editor asks for it each time it draws.
    private const int LongestHint = 2000;
    private readonly ITextBuffer _buffer;
    // They follow the text when it changes.
    private IReadOnlyList<Fold> _folds = [];
    private int _version;

    private ScriptFolds(ITextBuffer buffer) => _buffer = buffer;

    public event EventHandler<SnapshotSpanEventArgs>? TagsChanged;

    /// <summary>The text of a script that is open, to call before the server reads it.</summary>
    /// <param name="path">The file.</param>
    public static ITextSnapshot? TextOf(string path) => Open.TryGetValue(path, out var folds) ? folds._buffer.CurrentSnapshot : null;

    /// <summary>Gives what the server found.</summary>
    /// <param name="path">The file.</param>
    /// <param name="text">The text that the server read.</param>
    /// <param name="ranges">The answer of the server: lines from zero.</param>
    public static void Set(string path, ITextSnapshot? text, JsonElement ranges)
    {
        if (ranges.ValueKind == JsonValueKind.Array && Open.TryGetValue(path, out var folds))
        {
            // Visual Studio can ask before the first view of the script asks for its folds.
            folds.Set(text?.TextBuffer == folds._buffer ? text : folds._buffer.CurrentSnapshot, ranges);
        }
    }

    public IEnumerable<ITagSpan<IStructureTag>> GetTags(NormalizedSnapshotSpanCollection spans)
    {
        if (spans.Count == 0)
        {
            yield break;
        }

        var text = spans[0].Snapshot;
        foreach (var fold in _folds)
        {
            var (header, body) = (fold.Header.GetSpan(text), fold.Body.GetSpan(text));
            // A change can leave nothing of it, until the server answers again.
            if (!body.IsEmpty && spans.IntersectsWith(new SnapshotSpan(header.Start, body.End)))
            {
                yield return new TagSpan<IStructureTag>(body, new StructureTag(
                    text, body, header, guideLineSpan: null, guideLineHorizontalAnchor: null, fold.Type, isCollapsible: true, isDefaultCollapsed: false, isImplementation: false, "...", new SnapshotSpan(header.Start, Math.Min(body.End - header.Start, LongestHint)).GetText()));
            }
        }
    }

    private void Set(ITextSnapshot text, JsonElement ranges)
    {
        // The answer for an older text can come last.
        if (text.Version.VersionNumber < _version)
        {
            return;
        }

        _version = text.Version.VersionNumber;
        List<Fold> folds = [];
        foreach (var range in ranges.EnumerateArray())
        {
            var (first, last) = (range.GetProperty("startLine").GetInt32(), range.GetProperty("endLine").GetInt32());
            if (first < last && last < text.LineCount)
            {
                var (start, end) = (text.GetLineFromLineNumber(first), text.GetLineFromLineNumber(last).End);
                folds.Add(new(
                    text.CreateTrackingSpan(start.Extent, SpanTrackingMode.EdgeExclusive),
                    text.CreateTrackingSpan(new SnapshotSpan(start.End, end), SpanTrackingMode.EdgeExclusive),
                    range.TryGetProperty("kind", out var kind) && kind.GetString() == "comment" ? PredefinedStructureTagTypes.Comment : PredefinedStructureTagTypes.Nonstructural));
            }
        }

        _folds = folds;
        var now = _buffer.CurrentSnapshot;
        TagsChanged?.Invoke(this, new(new(now, 0, now.Length)));
    }

    private sealed record Fold(ITrackingSpan Header, ITrackingSpan Body, string Type);

    [Export(typeof(ITaggerProvider))]
    [ContentType(ScriptContentType.Name)]
    [TagType(typeof(IStructureTag))]
    [method: ImportingConstructor]
    internal sealed class Provider(ITextDocumentFactoryService documents) : ITaggerProvider
    {
        public ITagger<T>? CreateTagger<T>(ITextBuffer buffer)
            where T : ITag => documents.TryGetTextDocument(buffer, out var document) ? buffer.Properties.GetOrCreateSingletonProperty(() => Follow(document)) as ITagger<T> : null;

        private ScriptFolds Follow(ITextDocument document)
        {
            var (folds, path) = (new ScriptFolds(document.TextBuffer), document.FilePath);
            Open[path] = folds;
            document.FileActionOccurred += (_, action) =>
            {
                if (action.FileActionType == FileActionTypes.DocumentRenamed)
                {
                    Forget();
                    path = action.FilePath;
                    Open[path] = folds;
                }
            };
            documents.TextDocumentDisposed += OnDisposed;
            return folds;

            void OnDisposed(object sender, TextDocumentEventArgs closed)
            {
                if (closed.TextDocument == document)
                {
                    documents.TextDocumentDisposed -= OnDisposed;
                    Forget();
                }
            }

            // The file can be open again already.
            void Forget() => ((ICollection<KeyValuePair<string, ScriptFolds>>)Open).Remove(new(path, folds));
        }
    }
}
