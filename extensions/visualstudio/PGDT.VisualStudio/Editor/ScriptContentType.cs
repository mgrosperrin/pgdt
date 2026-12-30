using System.ComponentModel.Composition;
using Microsoft.VisualStudio.LanguageServer.Client;
using Microsoft.VisualStudio.Utilities;

namespace PGDT.VisualStudio.Editor;

/// <summary>The content type of our scripts, which decides what the editor does with them.</summary>
[Export(typeof(IFilePathToContentTypeProvider))]
[Name("PGDT scripts")]
[FileExtension(".sql")]
[method: ImportingConstructor]
internal sealed class ScriptContentType(IContentTypeRegistryService contentTypes) : IFilePathToContentTypeProvider
{
    /// <summary>Its name. ProjectType.pkgdef has it too.</summary>
    public const string Name = "pgdt-sql";

    /// <summary>
    /// The extension of the copies of the scripts of Packages. They are in no project, so SQL Server Data Tools, when it is
    /// there, would open them as .sql files in its own editor.
    /// </summary>
    public const string PackageExtension = ".pgdt-sql";

    [Export]
    [FileExtension(PackageExtension)]
    [ContentType(Name)]
    internal static FileExtensionToContentTypeDefinition? PackageScript { get; }

    // Not the content type with TextMate: Visual Studio would look for the grammar of every .sql file (see Grammar).
    [Export]
    [Name(Name)]
    [BaseDefinition(CodeRemoteContentDefinition.CodeRemoteBaseTypeName)]
    internal static ContentTypeDefinition? Definition { get; }

    public bool TryGetContentTypeForFilePath(string filePath, out IContentType contentType)
    {
        contentType = OpenProjects.HasScript(filePath) ? contentTypes.GetContentType(Name) : contentTypes.UnknownContentType;
        return contentType != contentTypes.UnknownContentType;
    }
}
