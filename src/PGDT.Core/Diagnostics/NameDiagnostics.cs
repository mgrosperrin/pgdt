using System.Text;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Parsing;

namespace PGDT.Core.Diagnostics;

/// <summary>The Diagnostics about names.</summary>
public static class NameDiagnostics
{
    /// <summary>PGDT2001: PostgreSQL would cut the name.</summary>
    public static readonly DiagnosticDescriptor NameTooLong = new("PGDT2001", DiagnosticSeverity.Error);

    /// <summary>Checks every name of a script, in definitions and in references.</summary>
    /// <remarks>
    /// The parser cuts long names as PostgreSQL does, so they can only be seen in the text. Names with Unicode escapes
    /// (<c>U&amp;"..."</c>) and names inside the body of a routine are not checked.
    /// </remarks>
    public static IEnumerable<Diagnostic> CheckScript(ParsedScript script, string path)
    {
        ArgumentNullException.ThrowIfNull(script);
        return script.Tokens
            .Where(token => token.Kind == SqlTokenKind.Identifier && token.Span.Length > SqlIdentifier.MaximumBytes / 4)
            .Select(token =>
            {
                var position = 0;
                return SqlIdentifier.TryRead(script.Source.GetText(token.Span), ref position, out var name) && position == token.Span.Length
                    ? CheckLength(name, SourceLocation.Create(path, script.Source, token.Span))
                    : null;
            })
            .OfType<Diagnostic>();
    }

    /// <summary>Checks the length of a name.</summary>
    /// <returns>The Diagnostic, or <see langword="null"/> when the name is short enough.</returns>
    public static Diagnostic? CheckLength(string name, SourceLocation? location) => SqlIdentifier.IsTooLong(name)
        ? new(NameTooLong, location, CoreMessages.PGDT2001(name, SqlIdentifier.MaximumBytes, Encoding.UTF8.GetByteCount(name)))
        : null;
}
