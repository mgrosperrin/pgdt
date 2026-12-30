using System.ComponentModel.Composition;
using Microsoft.VisualStudio.Commanding;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor.Commanding;
using Microsoft.VisualStudio.Text.Editor.Commanding.Commands;
using Microsoft.VisualStudio.Utilities;

namespace PGDT.VisualStudio.Editor;

/// <summary>The comment commands. Visual Studio only gives them to a language that has a grammar or a service of its own.</summary>
[Export(typeof(ICommandHandler))]
[Name("PGDT comments")]
[ContentType(ScriptContentType.Name)]
internal sealed class CommentCommands : ICommandHandler<CommentSelectionCommandArgs>, ICommandHandler<UncommentSelectionCommandArgs>, ICommandHandler<ToggleLineCommentCommandArgs>
{
    public string DisplayName => Texts.LanguageServer;

    public CommandState GetCommandState(CommentSelectionCommandArgs args) => CommandState.Available;

    public CommandState GetCommandState(UncommentSelectionCommandArgs args) => CommandState.Available;

    public CommandState GetCommandState(ToggleLineCommentCommandArgs args) => CommandState.Available;

    public bool ExecuteCommand(CommentSelectionCommandArgs args, CommandExecutionContext executionContext) => Change(args, LineComments.Comment);

    public bool ExecuteCommand(UncommentSelectionCommandArgs args, CommandExecutionContext executionContext) => Change(args, LineComments.Uncomment);

    public bool ExecuteCommand(ToggleLineCommentCommandArgs args, CommandExecutionContext executionContext) => Change(args, LineComments.Toggle);

    private static bool Change(EditorCommandArgs args, Func<IReadOnlyList<string>, List<(int Line, int Column, int Remove, string Insert)>> change)
    {
        var snapshot = args.SubjectBuffer.CurrentSnapshot;
        List<ITextSnapshotLine> lines = [.. args.TextView.Selection.SelectedSpans.SelectMany(span => LinesOf(span.TranslateTo(snapshot, SpanTrackingMode.EdgeInclusive))).Distinct().OrderBy(line => line).Select(snapshot.GetLineFromLineNumber)];
        using var edit = args.SubjectBuffer.CreateEdit();
        foreach (var (line, column, remove, insert) in change([.. lines.Select(line => line.GetText())]))
        {
            edit.Replace(lines[line].Start + column, remove, insert);
        }

        edit.Apply();
        return true;
    }

    /// <summary>A selection that ends at the start of a line does not have this line.</summary>
    private static IEnumerable<int> LinesOf(SnapshotSpan span)
    {
        var (first, last) = (span.Start.GetContainingLine().LineNumber, span.End.GetContainingLine());
        var end = last.LineNumber > first && span.End == last.Start ? last.LineNumber - 1 : last.LineNumber;
        return Enumerable.Range(first, end - first + 1);
    }
}
