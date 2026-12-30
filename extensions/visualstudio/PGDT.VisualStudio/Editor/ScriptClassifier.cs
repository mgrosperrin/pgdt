using System.ComponentModel.Composition;
using Microsoft.VisualStudio.Language.StandardClassification;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Utilities;

namespace PGDT.VisualStudio.Editor;

/// <summary>Colors a script with the grammar. The colors are those of Visual Studio, so they follow its theme.</summary>
internal sealed class ScriptClassifier : IClassifier
{
    // The most precise first.
    private static readonly (string Scope, string Classification)[] Classifications =
    [
        ("comment", PredefinedClassificationTypeNames.Comment),
        ("string", PredefinedClassificationTypeNames.String),
        ("punctuation.definition.string", PredefinedClassificationTypeNames.String),
        ("constant.character", PredefinedClassificationTypeNames.String),
        ("constant.numeric", PredefinedClassificationTypeNames.Number),
        ("constant.language", PredefinedClassificationTypeNames.Keyword),
        ("keyword.operator", PredefinedClassificationTypeNames.Operator),
        ("keyword", PredefinedClassificationTypeNames.Keyword),
        ("storage.type", PredefinedClassificationTypeNames.Keyword),
        ("variable", PredefinedClassificationTypeNames.Identifier),
        ("entity.name", PredefinedClassificationTypeNames.Identifier),
    ];

    private readonly ITextBuffer _buffer;
    private readonly IClassificationTypeRegistryService _types;
    private readonly object _gate = new();
    private readonly LineStates _states = new(Grammar.Sql);
    private SnapshotSpan? _changed;

    private ScriptClassifier(ITextBuffer buffer, IClassificationTypeRegistryService types)
    {
        (_buffer, _types) = (buffer, types);
        // Before those who ask for the new colors.
        _buffer.ChangedHighPriority += OnChanging;
        _buffer.Changed += OnChanged;
    }

    public event EventHandler<ClassificationChangedEventArgs>? ClassificationChanged;

    public IList<ClassificationSpan> GetClassificationSpans(SnapshotSpan span)
    {
        var (snapshot, result) = (span.Snapshot, new List<ClassificationSpan>());
        lock (_gate)
        {
            // An old text has other lines: the editor asks again for the new one.
            if (snapshot != _buffer.CurrentSnapshot)
            {
                return result;
            }

            var last = snapshot.GetLineNumberFromPosition(span.End);
            for (var number = snapshot.GetLineNumberFromPosition(span.Start); number <= last; number++)
            {
                var line = snapshot.GetLineFromLineNumber(number);
                Grammar.Tokenize(line.GetText(), _states.Before(number, other => LineOf(snapshot, other)), (start, length, scope) =>
                {
                    if (Array.Find(Classifications, item => scope.StartsWith(item.Scope, StringComparison.Ordinal)).Classification is { } name && _types.GetClassificationType(name) is { } type)
                    {
                        result.Add(new(new(line.Start + start, length), type));
                    }
                });
            }
        }

        return result;
    }

    private void OnChanging(object sender, TextContentChangedEventArgs change)
    {
        if (change.Changes.Count == 0)
        {
            return;
        }

        var after = change.After;
        var first = after.GetLineNumberFromPosition(change.Changes[0].NewPosition);
        var last = after.GetLineNumberFromPosition(change.Changes[change.Changes.Count - 1].NewEnd);
        int end;
        lock (_gate)
        {
            end = _states.Change(first, last, after.LineCount - change.Before.LineCount, after.LineCount, number => LineOf(after, number));
        }

        // The editor reads the lines that changed by itself.
        _changed = end > last ? new SnapshotSpan(after.GetLineFromLineNumber(first).Start, after.GetLineFromLineNumber(end).End) : null;
    }

    private void OnChanged(object sender, TextContentChangedEventArgs change)
    {
        if (_changed is { } span)
        {
            _changed = null;
            ClassificationChanged?.Invoke(this, new(span));
        }
    }

    private static string LineOf(ITextSnapshot snapshot, int number) => snapshot.GetLineFromLineNumber(number).GetText();

    [Export(typeof(IClassifierProvider))]
    [ContentType(ScriptContentType.Name)]
    [method: ImportingConstructor]
    internal sealed class Provider(IClassificationTypeRegistryService types) : IClassifierProvider
    {
        public IClassifier GetClassifier(ITextBuffer textBuffer) => textBuffer.Properties.GetOrCreateSingletonProperty(() => new ScriptClassifier(textBuffer, types));
    }
}
