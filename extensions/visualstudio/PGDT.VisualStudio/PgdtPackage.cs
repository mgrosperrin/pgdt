using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using PGDT.VisualStudio.Editor;

namespace PGDT.VisualStudio;

/// <summary>
/// Has the commands, the page of options, and the resources that Visual Studio asks by number (VSPackage.resx). What a
/// project does is in the components of ProjectSystem and Editor, which Visual Studio loads for our projects only.
/// </summary>
[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[ProvideBindingPath]
[ProvideMenuResource("Menus.ctmenu", 1)]
[ProvideOptionPage(typeof(ServerOptions), "PGDT", "Language server", 120, 121, true)]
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

        commands.AddCommand(new OleMenuCommand((_, _) => JoinableTaskFactory.RunAsync(RestartServerAsync).FileAndForget("pgdt/restart"), new CommandID(Commands, RestartServer)));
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
