using System.ComponentModel.Composition;
using Microsoft.VisualStudio.ProjectSystem;
using Microsoft.VisualStudio.ProjectSystem.VS.Properties;

namespace PGDT.VisualStudio.ProjectSystem;

/// <summary>
/// Makes the command Properties open the property editor. Without a provider, Visual Studio says that there are no property
/// pages. The capability <c>ProjectPropertiesEditor</c> selects the editor, which takes its pages from the rules: it does
/// not use the page given here.
/// </summary>
[Export(typeof(IVsProjectDesignerPageProvider))]
[AppliesTo(PgdtPackage.Capability)]
internal sealed class PropertyPages : IVsProjectDesignerPageProvider
{
    public Task<IReadOnlyCollection<IPageMetadata>> GetPagesAsync() => Task.FromResult<IReadOnlyCollection<IPageMetadata>>([new Page()]);

    private sealed class Page : IPageMetadata
    {
        public string Name => "Database";
        public Guid PageGuid { get; } = new("5d0a4c1e-3a53-4f0b-9f0e-6f8f3c0f7b21");
        public int PageOrder => 0;
        public bool HasConfigurationCondition => false;
    }
}
