using PGDT.Text;

namespace PGDT.Core.Modeling;

/// <summary>A place in a file.</summary>
/// <param name="Path">The path given to the tool, with forward slashes. It is relative in a Package.</param>
/// <param name="Span">The characters.</param>
/// <param name="Lines">The same range in lines and characters, starting at zero.</param>
public sealed record SourceLocation(string Path, TextSpan Span, LinePositionSpan Lines)
{
    /// <summary>Creates a location from a span of a text.</summary>
    public static SourceLocation Create(string path, SourceText text, TextSpan span)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(text);
        return new(
            path.Replace('\\', '/'),
            span,
            new(text.GetLinePosition(span.Start), text.GetLinePosition(span.End)));
    }

    /// <summary>The path, line and character, starting at one: <c>tables/orders.sql(3,5)</c>.</summary>
    public override string ToString() => string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"{Path}({Lines.Start.Line + 1},{Lines.Start.Character + 1})");
}
