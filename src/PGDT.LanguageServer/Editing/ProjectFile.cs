using System.Security;
using System.Text;
using PGDT.Text;

namespace PGDT.LanguageServer.Editing;

/// <summary>Changes the text of a project file, and nothing around: people write these files.</summary>
internal static class ProjectFile
{
    /// <summary>Finds where to add an item: after the last one of its kind, or at the end.</summary>
    /// <returns>Which text goes, most often nothing, and what to write there. <see langword="null"/> when the text is not a project.</returns>
    public static (TextSpan Span, string Text)? AddItem(string text, string item, string include)
    {
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var line = $"<{item} Include=\"{Escape(include)}\" />";
        var last = LastItem(text, item);
        if (last >= 0 && IsAlwaysThere(text[..last]))
        {
            var start = text.LastIndexOf('\n', last) + 1;
            var indent = text[start..last];
            var end = text.IndexOf('>', last);
            if (end >= 0 && text[end - 1] != '/')
            {
                end = text.IndexOf($"</{item}>", end, StringComparison.Ordinal) is >= 0 and var closing ? closing + item.Length + 2 : -1;
            }

            if (end >= 0 && string.IsNullOrWhiteSpace(indent))
            {
                return (new(end + 1, 0), newLine + indent + line);
            }
        }

        var close = text.LastIndexOf("</Project>", StringComparison.Ordinal);
        var isNewLine = close <= 0 || text[close - 1] == '\n';
        var added = $"  <ItemGroup>{newLine}    {line}{newLine}  </ItemGroup>{newLine}";
        if (close >= 0)
        {
            return (new(close, 0), (isNewLine ? "" : newLine) + added);
        }

        // <Project Sdk="..." />
        var trimmed = text.TrimEnd();
        return trimmed.EndsWith("/>", StringComparison.Ordinal) && trimmed.LastIndexOf('<') is >= 0 and var opening && trimmed.AsSpan(opening).StartsWith("<Project")
            ? (TextSpan.FromBounds(trimmed.AsSpan(0, trimmed.Length - 2).TrimEnd().Length, trimmed.Length), $">{newLine}{added}</Project>") : null;
    }

    /// <summary>Whether what is at the end of a text counts in every build: not with a condition, nor in a target.</summary>
    private static bool IsAlwaysThere(string before) =>
        before.LastIndexOf("<ItemGroup", StringComparison.Ordinal) is >= 0 and var group && before.AsSpan(group).StartsWith("<ItemGroup>")
        && before.LastIndexOf("<Target", StringComparison.Ordinal) <= before.LastIndexOf("</Target>", StringComparison.Ordinal)
        && before.LastIndexOf("<Choose", StringComparison.Ordinal) <= before.LastIndexOf("</Choose>", StringComparison.Ordinal);

    /// <summary>The last item of a kind that is not in a comment.</summary>
    private static int LastItem(string text, string item)
    {
        for (var last = text.LastIndexOf($"<{item} ", StringComparison.Ordinal); last >= 0; last = last == 0 ? -1 : text.LastIndexOf($"<{item} ", last - 1, StringComparison.Ordinal))
        {
            var comment = text.LastIndexOf("<!--", last, StringComparison.Ordinal);
            if (comment < 0 || text.IndexOf("-->", comment, StringComparison.Ordinal) is var end && end >= 0 && end < last)
            {
                return last;
            }
        }

        return -1;
    }

    /// <summary>A value for MSBuild, in XML.</summary>
    private static string Escape(string value)
    {
        var result = new StringBuilder();
        foreach (var character in value)
        {
            result.Append(character is '%' or '$' or '@' or '\'' or '(' or ')' or ';' or '?' or '*' ? $"%{(int)character:X2}" : character.ToString());
        }

        return SecurityElement.Escape(result.ToString());
    }
}
