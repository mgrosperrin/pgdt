using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using PGDT.VisualStudio.Database;
using PGDT.VisualStudio.Editor;
using PGDT.VisualStudio.Windows;

namespace PGDT.VisualStudio;

/// <summary>
/// Has the commands, the page of options, and the resources that Visual Studio asks by number (VSPackage.resx). What a
/// project does is in the components of ProjectSystem and Editor, which Visual Studio loads for our projects only.
/// </summary>
[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[ProvideBindingPath]
[ProvideMenuResource("Menus.ctmenu", 1)]
[ProvideOptionPage(typeof(ServerOptions), "PGDT", "Language server", 120, 121, true)]
[ProvideToolWindow(typeof(CompareWindow), MultiInstances = true, Transient = true, DocumentLikeTool = true)]
[ProvideUIContextRule(OnProject, "PGDT project", "Project", ["Project"], ["ActiveProjectCapability:" + Capability])]
[ProvideUIContextRule(OnPublishFile, "PGDT publish", "Package | (Profile & Project)", ["Package", "Profile", "Project"], [@"HierSingleSelectionName:\.pgpac$", @"HierSingleSelectionName:\.publish\.json$", "ActiveProjectCapability:" + Capability])]
[ProvideUIContextRule(OnComparison, "PGDT comparison", "File", ["File"], [@"HierSingleSelectionName:\.pgcompare\.json$"])]
[Guid(Id)]
public sealed class PgdtPackage : AsyncPackage
{
    /// <summary>The GUID that ProjectType.pkgdef and the templates have too.</summary>
    public const string Id = "0c4a5f0e-6b1d-4a57-9f3e-2f7a3f1d8c21";

    /// <summary>The capability that PGDT.Sdk gives to its projects.</summary>
    internal const string Capability = "PGDT";

    // Commands.vsct has the same.
    private static readonly Guid Commands = new("6d6f3b8a-2c55-4f1b-9d0a-7f6f5a3c9b12");
    private const int RestartServer = 0x0100;
    private const int Compare = 0x0101;
    private const int Import = 0x0102;
    private const int ManageConnections = 0x0103;
    private const int PublishProject = 0x0104;
    private const int CompareProject = 0x0105;
    private const int PublishFile = 0x0106;
    private const int OpenComparison = 0x0107;
    private const string OnProject = "0b7d52a4-6a0e-4c0c-9f3b-0d6f6fd3a401";
    private const string OnPublishFile = "0b7d52a4-6a0e-4c0c-9f3b-0d6f6fd3a402";
    private const string OnComparison = "0b7d52a4-6a0e-4c0c-9f3b-0d6f6fd3a403";

    private int _comparisons;

    /// <summary>The options that a person chose.</summary>
    internal static T Options<T>()
        where T : DialogPage
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var shell = (IVsShell)GetGlobalService(typeof(SVsShell));
        var id = new Guid(Id);
        Microsoft.VisualStudio.ErrorHandler.ThrowOnFailure(shell.LoadPackage(ref id, out var package));
        return (T)((PgdtPackage)package).GetDialogPage(typeof(T));
    }

    /// <inheritdoc />
    protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        if (await GetServiceAsync(typeof(IMenuCommandService)) is not OleMenuCommandService commands)
        {
            return;
        }

        Add(RestartServer, RestartServerAsync);
        Add(Compare, () => CompareAsync(null, null));
        Add(CompareProject, () => CompareAsync(SelectedProject(), null));
        Add(OpenComparison, () => CompareAsync(null, SelectedFile()));
        Add(PublishProject, () => PublishAsync(SelectedProject(), null));
        Add(PublishFile, () => SelectedFile() is { } file && file.EndsWith(".pgpac", StringComparison.OrdinalIgnoreCase) ? PublishAsync(file, null) : PublishAsync(SelectedProject(), SelectedFile()));
        Add(Import, () => ShowAsync(() => new ImportDialog(DatabaseServices.Instance).ShowModal()));
        Add(ManageConnections, () => ShowAsync(() => new ConnectionsDialog(DatabaseServices.Instance.Pgdt.Connections).ShowModal()));

        void Add(int id, Func<Task> action) =>
            commands.AddCommand(new OleMenuCommand((_, _) => JoinableTaskFactory.RunAsync(() => DatabaseServices.TryAsync(action)).FileAndForget("pgdt/command"), new CommandID(Commands, id)));
    }

    private static string? SelectedFile()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return ((DTE2)GetGlobalService(typeof(DTE))).SelectedItems is { Count: > 0 } items && items.Item(1).ProjectItem is { FileCount: > 0 } item ? item.FileNames[1] : null;
    }

    /// <summary>The project that is selected, or the one of the file that is selected.</summary>
    private static string? SelectedProject()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return ((DTE2)GetGlobalService(typeof(DTE))).SelectedItems is { Count: > 0 } items ? (items.Item(1).Project ?? items.Item(1).ProjectItem?.ContainingProject)?.FullName : null;
    }

    private async Task ShowAsync(Action show)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync();
        show();
    }

    /// <summary>Opens a comparison: empty, of a project, or one that is saved.</summary>
    private async Task CompareAsync(string? project, string? file)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync();
        var window = (CompareWindow)await ShowToolWindowAsync(typeof(CompareWindow), _comparisons++, true, DisposalToken);
        if (file is not null)
        {
            DatabaseServices.Try(() =>
            {
                if (!window.Model.Load(file))
                {
                    throw new Failure(Texts.Get("NotAComparison", file));
                }
            });
        }
        else if (project is not null)
        {
            // A project is what someone wants, and a database is what changes.
            window.Model.SetSides(Side.Of(project), null);
        }
    }

    private async Task PublishAsync(string? source, string? profile)
    {
        if (source is null)
        {
            return;
        }

        await JoinableTaskFactory.SwitchToMainThreadAsync();
        var model = new PublishModel(DatabaseServices.Instance.Pgdt, Side.Of(source), null, new());
        if (profile is not null)
        {
            model.LoadProfile(profile);
        }

        new PublishDialog(DatabaseServices.Instance, model).ShowModal();
    }

    private async Task RestartServerAsync()
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync();
        if (await GetServiceAsync(typeof(SComponentModel)) is IComponentModel components)
        {
            await components.GetService<LanguageServer>().RestartAsync();
        }
    }
}
