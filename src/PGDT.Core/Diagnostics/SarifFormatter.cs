using System.Globalization;
using System.Text.Json;
using PGDT.Core.Messages;
using PGDT.Text;

namespace PGDT.Core.Diagnostics;

/// <summary>
/// Writes Diagnostics in SARIF 2.1.0, the format that GitHub code scanning and other tools read. The ids and the
/// arguments are there besides the text, so that a tool can write the text again.
/// </summary>
/// <param name="catalog">The texts.</param>
/// <param name="culture">The language of the results. The one of the rules is English.</param>
public sealed class SarifFormatter(MessageCatalog catalog, CultureInfo culture)
{
    private const string SourceRoot = "%SRCROOT%";

    /// <summary>Writes a log, as the properties of the current object.</summary>
    /// <param name="writer">Where to write.</param>
    /// <param name="diagnostics">What to write.</param>
    /// <param name="toolVersion">The version of PGDT.</param>
    /// <param name="root">The folder that a tool shows: the paths in the log start there.</param>
    /// <param name="baseDirectory">Where the relative paths of the Diagnostics start.</param>
    /// <param name="subject">The file that the command is about, for the Diagnostics that have no place: GitHub wants one for each.</param>
    public void Write(Utf8JsonWriter writer, IReadOnlyList<Diagnostic> diagnostics, string toolVersion, string root, string baseDirectory, string? subject = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(diagnostics);
        var rules = diagnostics.GroupBy(diagnostic => diagnostic.Code, StringComparer.Ordinal).OrderBy(rule => rule.Key, StringComparer.Ordinal).ToList();
        writer.WriteString("$schema", "https://json.schemastore.org/sarif-2.1.0.json");
        writer.WriteString("version", "2.1.0");
        writer.WriteStartArray("runs");
        writer.WriteStartObject();
        writer.WriteStartObject("tool");
        writer.WriteStartObject("driver");
        writer.WriteString("name", "PGDT");
        writer.WriteString("semanticVersion", toolVersion);
        writer.WriteString("informationUri", "https://github.com/mgrosperrin/pgdt");
        writer.WriteStartArray("rules");
        foreach (var rule in rules)
        {
            writer.WriteStartObject();
            writer.WriteString("id", rule.Key);
            writer.WriteString("helpUri", rule.First().Descriptor.HelpLink.ToString());
            writer.WriteStartObject("messageStrings");
            foreach (var message in rule.Select(diagnostic => diagnostic.Message).DistinctBy(message => message.Id))
            {
                writer.WriteStartObject(message.Id);
                writer.WriteString("text", catalog.GetFormat(message));
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteString("columnKind", "utf16CodeUnits");
        writer.WriteStartArray("results");
        foreach (var diagnostic in diagnostics)
        {
            writer.WriteStartObject();
            writer.WriteString("ruleId", diagnostic.Code);
            writer.WriteNumber("ruleIndex", rules.FindIndex(rule => rule.Key == diagnostic.Code));
            writer.WriteString("level", diagnostic.Severity switch
            {
                DiagnosticSeverity.Error => "error",
                DiagnosticSeverity.Warning => "warning",
                _ => "note",
            });
            writer.WriteStartObject("message");
            writer.WriteString("id", diagnostic.Message.Id);
            writer.WriteStartArray("arguments");
            foreach (var argument in diagnostic.Message.Arguments)
            {
                writer.WriteStringValue(argument.Value.Message is { } nested ? catalog.Render(nested, culture) : argument.Value.ToString());
            }

            writer.WriteEndArray();
            writer.WriteString("text", catalog.Render(diagnostic.Message, culture));
            writer.WriteEndObject();
            WriteLocation(diagnostic.Location?.Path ?? subject ?? root, diagnostic.Location?.Lines);

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteEndArray();

        void WriteLocation(string file, LinePositionSpan? place)
        {
            var path = Path.GetFullPath(file, baseDirectory);
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            var isInside = !Path.IsPathRooted(relative) && relative.Split('/')[0] != "..";
            writer.WriteStartArray("locations");
            writer.WriteStartObject();
            writer.WriteStartObject("physicalLocation");
            writer.WriteStartObject("artifactLocation");
            writer.WriteString("uri", isInside ? string.Join('/', relative.Split('/').Select(Uri.EscapeDataString)) : new Uri(path).AbsoluteUri);
            if (isInside)
            {
                writer.WriteString("uriBaseId", SourceRoot);
            }

            writer.WriteEndObject();
            if (place is { } lines)
            {
                writer.WriteStartObject("region");
                writer.WriteNumber("startLine", lines.Start.Line + 1);
                writer.WriteNumber("startColumn", lines.Start.Character + 1);
                writer.WriteNumber("endLine", lines.End.Line + 1);
                writer.WriteNumber("endColumn", lines.End.Character + 1);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndArray();
        }
    }
}
