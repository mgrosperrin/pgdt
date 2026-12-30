using System.Windows;
using System.Windows.Controls;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Connected.CredentialStorage;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Shell.Settings;
using PGDT.VisualStudio.Database;
using PGDT.VisualStudio.Editor;

namespace PGDT.VisualStudio.Windows;

/// <summary>What the windows share: pgdt, the connections, and what they ask Visual Studio.</summary>
internal sealed class DatabaseServices : IWorkbench
{
    private static DatabaseServices? _instance;

    private DatabaseServices()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Pgdt = new(this, new(new Settings(), new Safe()));
        DeleteOldScripts();
    }

    /// <summary>The only one: a password that is not saved is for all the windows.</summary>
    public static DatabaseServices Instance
    {
        get
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return _instance ??= new();
        }
    }

    public Pgdt Pgdt { get; }

    public string Program => LanguageServer.PathOf("pgdt");

    public string Language => Texts.Language;

    /// <summary>The folder of the solution, or the one of the documents of the person.</summary>
    public string Folder
    {
        get
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return Dte.Solution?.FullName is { Length: > 0 } solution ? Path.GetDirectoryName(solution)! : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }
    }

    private static string Scripts => Path.Combine(Path.GetTempPath(), "pgdt-scripts");

    private static DTE2 Dte
    {
        get
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return (DTE2)Package.GetGlobalService(typeof(DTE));
        }
    }

    public async Task SaveAllAsync()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        foreach (Document document in Dte.Documents)
        {
            // Only what is in the projects: a new text that nobody saved would ask for its name.
            if (!document.Saved && Path.IsPathRooted(document.FullName) && File.Exists(document.FullName))
            {
                document.Save();
            }
        }

        foreach (EnvDTE.Project project in Dte.Solution.Projects)
        {
            if (project.FullName.EndsWith(".pgproj", StringComparison.OrdinalIgnoreCase) && !project.Saved)
            {
                project.Save();
            }
        }
    }

    public async Task<string?> AskPasswordAsync(Connection connection)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        return new ConnectionDialog(Pgdt.Connections, connection, onlyPassword: true).ShowModal() == true ? Pgdt.Connections.PasswordOf(connection.Id) : null;
    }

    public async Task ShowTextAsync(string name, string text)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        // A file of nobody: the editor only knows files. The person saves it where it belongs.
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(Scripts, Guid.NewGuid().ToString("N"))).FullName, name);
        File.WriteAllText(path, text);
        OpenProjects.AddScript(path);
        // Not in the editor of SQL Server Data Tools, which takes the .sql files that are in no project.
        VsShellUtilities.OpenDocumentWithSpecificEditor(ServiceProvider.GlobalProvider, path, Microsoft.VisualStudio.VSConstants.VsEditorFactoryGuid.TextEditor_guid, Microsoft.VisualStudio.VSConstants.LOGVIEWID.TextView_guid, out _, out _, out var window);
        Microsoft.VisualStudio.ErrorHandler.ThrowOnFailure(window.Show());
    }

    public void Log(string line) => Output.Write(line);

    /// <summary>Shows how both sides define an object, in the window of Visual Studio for differences.</summary>
    public static void ShowDifference(CompareItem item)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        using var folder = new TemporaryFolder(keep: true);
        var name = string.Concat((item.Kind + "." + item.Name).Select(letter => Path.GetInvalidFileNameChars().Contains(letter) ? '_' : letter));
        // Long names of functions have all their arguments.
        name = name.Length > 80 ? name.Substring(0, 80) : name;
        var (before, after) = (folder.Write(name + ".target.sql", item.Difference.Scripts?.Before ?? ""), folder.Write(name + ".source.sql", item.Difference.Scripts?.After ?? ""));
        OpenProjects.AddScript(before);
        OpenProjects.AddScript(after);
        const __VSDIFFSERVICEOPTIONS Temporary = __VSDIFFSERVICEOPTIONS.VSDIFFOPT_LeftFileIsTemporary | __VSDIFFSERVICEOPTIONS.VSDIFFOPT_RightFileIsTemporary;
        ((IVsDifferenceService)Package.GetGlobalService(typeof(SVsDifferenceService)))
            .OpenComparisonWindow2(before, after, item.Name, item.Difference.Message, Texts.Get("InTarget"), Texts.Get("InSource"), "", "", (uint)Temporary);
    }

    /// <summary>Shows a menu under a button, to choose a project, a package or a connection.</summary>
    public void PickSide(Button button, Action<Side> choose, bool onlyDatabases = false)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var (menu, folder) = (new ContextMenu { PlacementTarget = button }, Folder);
        menu.SetResourceReference(FrameworkElement.StyleProperty, VsResourceKeys.ContextMenuStyleKey);
        if (!onlyDatabases)
        {
            foreach (var project in OpenProjects.Files.OrderBy(file => file, StringComparer.OrdinalIgnoreCase))
            {
                Add(Path.GetFileNameWithoutExtension(project), () => choose(Side.Of(project)), Texts.Get("IsProject"));
            }

            Add(Texts.Get("OpenPackage"), () =>
            {
                if (PickFile(Texts.Get("PackageFiles") + "|*.pgpac", folder) is { } file)
                {
                    choose(Side.Of(file));
                }
            });
            menu.Items.Add(new Separator());
        }

        foreach (var connection in Pgdt.Connections.All)
        {
            Add(connection.Name, () => choose(Side.Of(connection)), $"{connection.Host}/{connection.Database}");
        }

        Add(Texts.Get("AddConnection"), () =>
        {
            var dialog = new ConnectionDialog(Pgdt.Connections, null);
            dialog.ShowModal();
            if (dialog.Result is { } connection)
            {
                choose(Side.Of(connection));
            }
        });
        menu.IsOpen = true;

        void Add(string text, Action action, string? more = null)
        {
            // A text and not a header: a header takes _ for a key.
            var item = new MenuItem { Header = new TextBlock { Text = more is null ? text : $"{text}  ({more})" } };
            System.Windows.Automation.AutomationProperties.SetName(item, text);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }

    public static string? PickFile(string filter, string folder)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter, InitialDirectory = folder };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public static string? PickNewFile(string filter, string extension, string folder)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = filter, InitialDirectory = folder, AddExtension = false };
        if (dialog.ShowDialog() != true)
        {
            return null;
        }

        if (dialog.FileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            return dialog.FileName;
        }

        // The dialog only knows the name without the extension.
        var file = dialog.FileName + extension;
        return !File.Exists(file) || MessageDialog.Show("PGDT", Texts.Get("ReplaceFile", file), MessageDialogCommandSet.YesNo) == MessageDialogCommand.Yes ? file : null;
    }

    public static string? PickFolder(string folder)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var shell = (IVsUIShell)Package.GetGlobalService(typeof(SVsUIShell));
        shell.GetDialogOwnerHwnd(out var owner);
        // The dialog of Visual Studio, because the one of .NET Framework is a tree.
        var path = System.Runtime.InteropServices.Marshal.AllocCoTaskMem(2 * 1000);
        try
        {
            System.Runtime.InteropServices.Marshal.WriteInt16(path, 0);
            VSBROWSEINFOW[] browse = [new() { lStructSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<VSBROWSEINFOW>(), hwndOwner = owner, pwzDirName = path, nMaxDirName = 1000, pwzInitialDir = folder }];
            return Microsoft.VisualStudio.ErrorHandler.Succeeded(shell.GetDirectoryViaBrowseDlg(browse)) ? System.Runtime.InteropServices.Marshal.PtrToStringUni(path) : null;
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeCoTaskMem(path);
        }
    }

    /// <summary>Opens a project: in the solution, or in a new one.</summary>
    public static async Task OpenProjectAsync(string project)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        Dte.Solution.AddFromFile(project, Exclusive: !Dte.Solution.IsOpen);
    }

    /// <summary>Does something short, and says what went wrong.</summary>
    public static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (!Microsoft.VisualStudio.ErrorHandler.IsCriticalException(exception))
        {
            MessageDialog.Show("PGDT", exception.Message, MessageDialogCommandSet.Ok);
        }
    }

    /// <inheritdoc cref="Try" />
    public static async Task TryAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exception) when (exception is not OperationCanceledException && !Microsoft.VisualStudio.ErrorHandler.IsCriticalException(exception))
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            MessageDialog.Show("PGDT", exception.Message, MessageDialogCommandSet.Ok);
        }
    }

    /// <summary>Deletes the scripts that nobody changed for a week. A person can have worked in one of them.</summary>
    private static void DeleteOldScripts()
    {
        try
        {
            foreach (var folder in Directory.Exists(Scripts) ? Directory.GetDirectories(Scripts) : [])
            {
                if (Directory.GetFiles(folder).All(file => File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-7)))
                {
                    Directory.Delete(folder, true);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The next time.
        }
    }

    /// <summary>The settings of the person in Visual Studio. They are in no file of the solution.</summary>
    private sealed class Settings : ITextStore
    {
        private const string Collection = "PGDT";
        private readonly Microsoft.VisualStudio.Settings.WritableSettingsStore _store = new ShellSettingsManager(ServiceProvider.GlobalProvider).GetWritableSettingsStore(Microsoft.VisualStudio.Settings.SettingsScope.UserSettings);

        public string? Get(string key) => _store.PropertyExists(Collection, key) ? _store.GetString(Collection, key) : null;

        public void Set(string key, string value)
        {
            _store.CreateCollection(Collection);
            _store.SetString(Collection, key, value);
        }

        public void Remove(string key)
        {
            if (_store.PropertyExists(Collection, key))
            {
                _store.DeleteProperty(Collection, key);
            }
        }
    }

    /// <summary>The safe of Visual Studio, which is the Credential Manager of Windows.</summary>
    private sealed class Safe : ITextStore
    {
        private readonly IVsCredentialStorageService _service = (IVsCredentialStorageService)Package.GetGlobalService(typeof(SVsCredentialStorageService));

        public string? Get(string key) => _service.Retrieve(KeyOf(key))?.TokenValue;

        public void Set(string key, string value) => _service.Add(KeyOf(key), value);

        public void Remove(string key) => _service.Remove(KeyOf(key));

        private IVsCredentialKey KeyOf(string key) => _service.CreateCredentialKey("PGDT", key, "connection", "password");
    }
}
