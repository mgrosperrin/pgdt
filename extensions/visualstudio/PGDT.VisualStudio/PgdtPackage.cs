using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;

namespace PGDT.VisualStudio;

/// <summary>
/// Holds the resources that Visual Studio asks by number (VSPackage.resx). What a project does is in the components of
/// ProjectSystem, which Visual Studio loads for our projects only.
/// </summary>
[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[ProvideBindingPath]
[Guid(Id)]
public sealed class PgdtPackage : AsyncPackage
{
    /// <summary>The GUID that ProjectType.pkgdef and the templates have too.</summary>
    public const string Id = "0c4a5f0e-6b1d-4a57-9f3e-2f7a3f1d8c21";

    /// <summary>The capability that PGDT.Sdk gives to its projects.</summary>
    internal const string Capability = "PGDT";
}
