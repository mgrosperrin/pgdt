using System.ComponentModel.Composition;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.ProjectSystem;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Utilities;

namespace PGDT.VisualStudio.Editor;

/// <summary>
/// Visual Studio asks the content type of a file once, when it opens it. A script can be open before its project, or stay
/// after it: this changes its content type then.
/// </summary>
[Export]
[method: ImportingConstructor]
internal sealed class OpenScripts(IVsEditorAdaptersFactoryService editors, IFileToContentTypeService types, IContentTypeRegistryService names)
{
    private int _isFollowing;

    /// <summary>The first project of ours starts it.</summary>
    [method: ImportingConstructor]
    internal sealed class Starter(UnconfiguredProject project, OpenScripts scripts)
    {
        [ProjectAutoLoad(startAfter: ProjectLoadCheckpoint.ProjectInitialCapabilitiesEstablished)]
        [AppliesTo(PgdtPackage.Capability)]
        public Task StartAsync()
        {
            _ = project;
            if (Interlocked.Exchange(ref scripts._isFollowing, 1) == 0)
            {
                OpenProjects.ScriptsChanged += () => scripts.UpdateAsync().FileAndForget("pgdt/scripts");
            }

            scripts.UpdateAsync().FileAndForget("pgdt/scripts");
            return Task.CompletedTask;
        }
    }

    private async Task UpdateAsync()
    {
        await UpdateAsync(isEnd: false);
        // With its solution, Visual Studio also closes the scripts. A change in the middle of it breaks its editor.
        await Task.Delay(TimeSpan.FromSeconds(2));
        await UpdateAsync(isEnd: true);
    }

    private async Task UpdateAsync(bool isEnd)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        foreach (var document in new RunningDocumentTable(ServiceProvider.GlobalProvider))
        {
            // Only what the text editor shows. Another editor of .sql files keeps its own.
            if (!string.Equals(Path.GetExtension(document.Moniker), ".sql", StringComparison.OrdinalIgnoreCase)
                || document.DocData is not IVsTextBuffer data || editors.GetDocumentBuffer(data) is not { } buffer)
            {
                continue;
            }

            var isOurs = buffer.ContentType.IsOfType(ScriptContentType.Name);
            if (isOurs != OpenProjects.HasScript(document.Moniker) && isOurs == isEnd)
            {
                buffer.ChangeContentType(isOurs ? types.GetContentTypeForFilePath(document.Moniker) : names.GetContentType(ScriptContentType.Name), null);
            }
        }
    }
}
