namespace PGDT.VisualStudio.Editor;

/// <summary>Reads what the language server writes.</summary>
internal static class ServerText
{
    /// <summary>
    /// The path of a file on Windows. <see cref="Uri.LocalPath"/> gives /C:/x for the file:///C%3A/x of the server.
    /// </summary>
    /// <param name="uri">An address. One that is not of a file stays as it is.</param>
    public static string PathOf(string uri)
    {
        const string File = "file://";
        if (!uri.StartsWith(File, StringComparison.OrdinalIgnoreCase))
        {
            return uri;
        }

        var path = Uri.UnescapeDataString(uri).Substring(File.Length).Replace('/', '\\');
        return path.Length > 2 && path[0] == '\\' && path[2] == ':' ? path.Substring(1) : @"\\" + path;
    }

    /// <summary>
    /// What a person can see of the last words of a server that falls. The message of an exception could quote a script, so
    /// only its type and the places in our code stay.
    /// </summary>
    /// <param name="line">What the runtime of .NET writes.</param>
    /// <param name="isAfterException">Whether the message of an exception can be there.</param>
    public static string? Safe(string line, ref bool isAfterException)
    {
        var text = line.TrimStart();
        var isException = text.StartsWith("Unhandled exception.", StringComparison.Ordinal) || text.StartsWith("--->", StringComparison.Ordinal);
        isAfterException |= isException;
        if (!isAfterException || text.StartsWith("at ", StringComparison.Ordinal))
        {
            return line;
        }

        return isException && line.IndexOf(": ", StringComparison.Ordinal) is > 0 and var end ? line.Substring(0, end) : isException ? line : null;
    }
}
