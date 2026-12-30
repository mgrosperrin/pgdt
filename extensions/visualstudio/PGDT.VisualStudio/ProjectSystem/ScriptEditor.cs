using System.ComponentModel.Composition;
using Microsoft.VisualStudio.ProjectSystem;

namespace PGDT.VisualStudio.ProjectSystem;

/// <summary>
/// Opens the scripts of our projects in the text editor. Without it, the editor for SQL Server takes every .sql file and
/// reports errors on valid PostgreSQL.
/// </summary>
[Export(typeof(IProjectSpecificEditorProvider))]
[AppliesTo(PgdtPackage.Capability)]
[Order(int.MaxValue)]
internal sealed class ScriptEditor : IProjectSpecificEditorProvider
{
    [ImportingConstructor]
    public ScriptEditor(UnconfiguredProject project) => _ = project;

    public Task<IProjectSpecificEditorInfo?> GetSpecificEditorAsync(string documentMoniker) => Task.FromResult<IProjectSpecificEditorInfo?>(
        string.Equals(Path.GetExtension(documentMoniker), ".sql", StringComparison.OrdinalIgnoreCase) ? new TextEditor() : null);

    public Task<bool> SetUseGlobalEditorAsync(string documentMoniker, bool useGlobalEditor) => Task.FromResult(false);

    private sealed class TextEditor : IProjectSpecificEditorInfo
    {
        public Guid EditorFactory => new("8B382828-6202-11D1-8870-0000F87579D2");
        public string DisplayName => Texts.ScriptEditor;
        public Guid DefaultView => Guid.Empty;
        public bool IsDefaultEditor => true;
    }
}
