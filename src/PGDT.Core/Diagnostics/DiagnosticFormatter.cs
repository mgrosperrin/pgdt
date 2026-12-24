using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;

namespace PGDT.Core.Diagnostics;

/// <summary>Writes Diagnostics as text or JSON, in the language the entry point was asked for.</summary>
public sealed class DiagnosticFormatter(IMessageCatalog catalog, CultureInfo culture)
{
    /// <summary>The version of <see cref="ToJson"/>. It changes when a reader of the previous version would be wrong.</summary>
    public const int JsonSchemaVersion = 1;

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// The canonical form that MSBuild and IDEs read, on one line: <c>path(line,column): error PGDT2001: message</c>.
    /// </summary>
    public string ToMSBuild(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);

        // MSBuild knows errors and warnings only; the rest is plain text to it.
        return $"{diagnostic.Location?.ToString() ?? "pgdt"}: {Name(diagnostic.Severity)} {diagnostic.Code}: {OneLine(Render(diagnostic))}";
    }

    /// <summary>The form for a terminal.</summary>
    public string ToText(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        var place = diagnostic.Location is null ? "" : $"\n  {diagnostic.Location}";
        return $"{Name(diagnostic.Severity)} {diagnostic.Code}: {Render(diagnostic)}{place}\n";
    }

    /// <summary>
    /// The form for programs. <c>code</c>, <c>messageId</c> and <c>arguments</c> are stable; <c>message</c> depends on
    /// the culture.
    /// </summary>
    public string ToJson(IEnumerable<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", JsonSchemaVersion);
            writer.WriteStartArray("diagnostics");
            foreach (var diagnostic in diagnostics)
            {
                writer.WriteStartObject();
                writer.WriteString("code", diagnostic.Code);
                writer.WriteString("severity", Name(diagnostic.Severity));
                ModelJson.WriteLocation(writer, "location", diagnostic.Location);
                WriteMessage(writer, diagnostic.Message);
                writer.WriteString("message", Render(diagnostic));
                writer.WriteString("helpLink", diagnostic.Descriptor.HelpLink.ToString());
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length) + "\n";
    }

    /// <summary>Writes the id and the arguments of a message into the current object.</summary>
    public static void WriteMessage(Utf8JsonWriter writer, Message message)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(message);
        writer.WriteString("messageId", message.Id);
        writer.WriteStartObject("arguments");
        foreach (var argument in message.Arguments)
        {
            writer.WritePropertyName(argument.Name);
            if (argument.Value.Message is { } nested)
            {
                writer.WriteStartObject();
                WriteMessage(writer, nested);
                writer.WriteEndObject();
            }
            else if (argument.Value.Number is { } number)
            {
                writer.WriteNumberValue(number);
            }
            else
            {
                writer.WriteStringValue(argument.Value.ToString());
            }
        }

        writer.WriteEndObject();
    }

    private static string Name(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => "error",
        DiagnosticSeverity.Warning => "warning",
        _ => "info",
    };

    private static string OneLine(string text) => text.ReplaceLineEndings(" ");

    private string Render(Diagnostic diagnostic) => catalog.Render(diagnostic.Message, culture);
}
