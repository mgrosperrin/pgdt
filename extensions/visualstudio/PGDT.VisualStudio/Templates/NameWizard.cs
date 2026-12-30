using EnvDTE;
using Microsoft.VisualStudio.TemplateWizard;

namespace PGDT.VisualStudio.Templates;

/// <summary>
/// Gives to a template the name that the user chose, without the extension of the file, and as an SQL identifier. The
/// templates of <c>VisualStudioGenerator</c> name this class.
/// </summary>
public sealed class NameWizard : IWizard
{
    /// <inheritdoc/>
    public void RunStarted(object automationObject, Dictionary<string, string> replacementsDictionary, WizardRunKind runKind, object[] customParams)
    {
        var name = Name(replacementsDictionary["$rootname$"], replacementsDictionary["$pgdtextension$"]);
        replacementsDictionary["$pgdtname$"] = name;
        replacementsDictionary["$pgdtidentifier$"] = PGDT.Templates.SqlIdentifier.Quote(name);
    }

    /// <inheritdoc/>
    public bool ShouldAddProjectItem(string filePath) => true;

    /// <inheritdoc/>
    public void BeforeOpeningFile(ProjectItem projectItem)
    {
    }

    /// <inheritdoc/>
    public void ProjectFinishedGenerating(Project project)
    {
    }

    /// <inheritdoc/>
    public void ProjectItemFinishedGenerating(ProjectItem projectItem)
    {
    }

    /// <inheritdoc/>
    public void RunFinished()
    {
    }

    /// <summary>The name without the extension of the template, which can have two parts, or without the one that the user wrote.</summary>
    internal static string Name(string file, string extension) =>
        file.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? file.Substring(0, file.Length - extension.Length) : Path.GetFileNameWithoutExtension(file);
}
