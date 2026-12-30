using System.ComponentModel.Composition;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.ProjectSystem;

namespace PGDT.VisualStudio.ProjectSystem;

/// <summary>The icons of Solution Explorer. They are images of Visual Studio, so they follow its theme.</summary>
[Export(typeof(IProjectTreePropertiesProvider))]
[AppliesTo(PgdtPackage.Capability)]
[Order(1000)]
internal sealed class ProjectIcons : IProjectTreePropertiesProvider
{
    public void CalculatePropertyValues(IProjectTreeCustomizablePropertyContext propertyContext, IProjectTreeCustomizablePropertyValues propertyValues)
    {
        if (propertyValues.Flags.Contains(ProjectTreeFlags.Common.ProjectRoot))
        {
            propertyValues.Icon = KnownMonikers.DatabaseProject.ToProjectSystemType();
        }
        else if (propertyContext.ItemType is "Build" or "PreDeploy" or "PostDeploy")
        {
            propertyValues.Icon = (propertyContext.ItemType == "Build" ? KnownMonikers.DatabaseScript : KnownMonikers.DeployDatabase).ToProjectSystemType();
        }
        else if (propertyContext.ItemType == "Refactorlog")
        {
            propertyValues.Icon = KnownMonikers.Rename.ToProjectSystemType();
        }
    }
}
