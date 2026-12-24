using System.Diagnostics.CodeAnalysis;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Text;

namespace PGDT.Compilation;

/// <summary>Reads files of a project from the disk.</summary>
public static class SourceFile
{
    /// <summary>Reads a file in UTF-8, with or without a byte order mark.</summary>
    /// <param name="fullPath">Where it is.</param>
    /// <param name="path">What Diagnostics show.</param>
    /// <param name="text">The content.</param>
    /// <param name="diagnostics">Where to report that it cannot be read.</param>
    public static bool TryRead(string fullPath, string path, [NotNullWhen(true)] out SourceText? text, DiagnosticBag diagnostics) =>
        TryRead(fullPath, path, out text, out _, diagnostics);

    /// <summary>Reads a file in UTF-8, and gives its bytes too.</summary>
    internal static bool TryRead(
        string fullPath, string path, [NotNullWhen(true)] out SourceText? text, [NotNullWhen(true)] out byte[]? bytes, DiagnosticBag diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        text = null;
        if (TryReadBytes(fullPath, path, out bytes, diagnostics))
        {
            try
            {
                text = SourceText.FromBytes(bytes);
            }
            catch (InvalidSourceEncodingException exception)
            {
                diagnostics.Add(new(CompilationDiagnostics.WrongEncoding, Start(path), CompilationMessages.PGDT0002(exception.ByteOffset)));
            }
        }

        return text is not null && bytes is not null;
    }

    /// <summary>Reads a file that is not a script.</summary>
    /// <param name="fullPath">Where it is.</param>
    /// <param name="path">What Diagnostics show.</param>
    /// <param name="bytes">The content.</param>
    /// <param name="diagnostics">Where to report that it cannot be read.</param>
    public static bool TryReadBytes(string fullPath, string path, [NotNullWhen(true)] out byte[]? bytes, DiagnosticBag diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        try
        {
            bytes = File.ReadAllBytes(fullPath);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The text of the exception is in the language of the machine: only its reason is told.
            diagnostics.Add(new(CompilationDiagnostics.UnreadableFile, Start(path), exception switch
            {
                FileNotFoundException or DirectoryNotFoundException => CompilationMessages.PGDT0001(CompilationMessages.FileMissing()),
                UnauthorizedAccessException => CompilationMessages.PGDT0001(CompilationMessages.FileForbidden()),
                _ => CompilationMessages.PGDT0001(CompilationMessages.FileInUse()),
            }));
            bytes = null;
            return false;
        }
    }

    /// <summary>The place of what is about a whole file.</summary>
    internal static SourceLocation Start(string path) => SourceLocation.Create(path, SourceText.From(""), new(0, 0));
}
