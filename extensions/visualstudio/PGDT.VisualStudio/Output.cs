using System.Globalization;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace PGDT.VisualStudio;

/// <summary>The pane PGDT of the Output window. It never gets a password nor the text of a script (rule C10).</summary>
internal static class Output
{
    private static IVsOutputWindowPane? _pane;

    /// <summary>Writes a line, from any thread. Nobody waits for it.</summary>
    public static void Write(string line) => AppendAsync(line).FileAndForget("pgdt/output");

    /// <summary>Shows the pane.</summary>
    public static async Task ShowAsync()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        Pane()?.Activate();
        if (Package.GetGlobalService(typeof(SVsUIShell)) is IVsUIShell shell)
        {
            var window = new Guid(ToolWindowGuids80.Outputwindow);
            if (ErrorHandler.Succeeded(shell.FindToolWindow((uint)__VSFINDTOOLWIN.FTW_fForceCreate, ref window, out var frame)))
            {
                frame.ShowNoActivate();
            }
        }
    }

    /// <summary>Writes a line, and ends when it is there.</summary>
    public static async Task AppendAsync(string line)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        Pane()?.OutputStringThreadSafe(string.Format(CultureInfo.InvariantCulture, "{0:HH:mm:ss} {1}{2}", DateTime.Now, line, Environment.NewLine));
    }

    private static IVsOutputWindowPane? Pane()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_pane is null && Package.GetGlobalService(typeof(SVsOutputWindow)) is IVsOutputWindow window)
        {
            var id = new Guid("2a0f6a3d-6f5e-4f43-8a52-1a9a5f7be0c4");
            window.CreatePane(ref id, "PGDT", 1, 0);
            window.GetPane(ref id, out _pane);
        }

        return _pane;
    }
}
