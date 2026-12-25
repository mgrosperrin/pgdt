using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;

namespace PGDT.Comparison;

/// <summary>A line of a report, and what is below it.</summary>
/// <param name="Sign">What comes before the text in a terminal, such as <c>+ </c>.</param>
/// <param name="Message">The text.</param>
/// <param name="Details">The lines below.</param>
public sealed record ReportItem(string Sign, Message Message, ImmutableArray<ReportItem> Details)
{
    /// <summary>A line with nothing below it.</summary>
    public ReportItem(Message message)
        : this("", message, [])
    {
    }
}

/// <summary>A part of a report.</summary>
public sealed record ReportSection(Message Title, IEnumerable<ReportItem> Items);

/// <summary>Writes reports in the formats of the command line, in the language that the entry point was asked for.</summary>
public sealed class ReportRenderer(IMessageCatalog catalog, CultureInfo culture)
{
    private const string SpecialInMarkdown = @"\`*_{}[]<>#|~";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>For a terminal.</summary>
    /// <param name="sides">What the report is about.</param>
    /// <param name="summary">The lines that say the most important.</param>
    /// <param name="sections">The rest.</param>
    public string ToText(IEnumerable<Message> sides, IEnumerable<Message> summary, IEnumerable<ReportSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        var text = new StringBuilder();
        foreach (var line in sides.Select(Render).Append("").Concat(summary.Select(Render)))
        {
            text.Append(line).Append('\n');
        }

        foreach (var (title, items) in sections)
        {
            text.Append('\n').Append(Render(title)).Append('\n');
            Write(items, 1);
        }

        return text.ToString();

        void Write(IEnumerable<ReportItem> items, int level)
        {
            foreach (var item in items)
            {
                text.Append(' ', level * 2).Append(item.Sign).Append(OneLine(Render(item.Message))).Append('\n');
                Write(item.Details, level + 1);
            }
        }
    }

    /// <summary>For a comment on a pull request or a report of a build.</summary>
    /// <param name="title">The title of the page.</param>
    /// <param name="sides">What the report is about.</param>
    /// <param name="summary">The lines that say the most important.</param>
    /// <param name="sections">The rest.</param>
    public string ToMarkdown(Message title, IEnumerable<Message> sides, IEnumerable<Message> summary, IEnumerable<ReportSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        var text = new StringBuilder($"# {Escape(title)}\n\n");
        text.AppendJoin("", sides.Select(side => $"- {Escape(side)}\n")).Append('\n').AppendJoin("\n\n", summary.Select(Escape)).Append('\n');
        foreach (var section in sections)
        {
            text.Append("\n## ").Append(Escape(section.Title)).Append("\n\n");
            Write(section.Items, 0);
        }

        return text.ToString();

        void Write(IEnumerable<ReportItem> items, int level)
        {
            foreach (var item in items)
            {
                text.Append(' ', level * 2).Append("- ").Append(Escape(item.Message)).Append('\n');
                Write(item.Details, level + 1);
            }
        }
    }

    /// <summary>For programs: one object.</summary>
    public static string ToJson(Action<Utf8JsonWriter> writeProperties)
    {
        ArgumentNullException.ThrowIfNull(writeProperties);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            writeProperties(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length) + "\n";
    }

    /// <summary>A message into the current object: its id, its arguments and its text.</summary>
    public void WriteMessage(Utf8JsonWriter writer, Message message)
    {
        ArgumentNullException.ThrowIfNull(writer);
        DiagnosticFormatter.WriteMessage(writer, message);
        writer.WriteString("message", Render(message));
    }

    /// <summary>What a selection changed by itself, as a property of the current object. Nothing without a selection.</summary>
    public void WriteSelection(Utf8JsonWriter writer, SelectionResult? selection)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (selection is null)
        {
            return;
        }

        writer.WriteStartObject("selection");
        Write("added", selection.Added);
        Write("leftOut", selection.LeftOut);
        writer.WriteEndObject();

        void Write(string name, IEnumerable<SelectedDifference> items)
        {
            writer.WriteStartArray(name);
            foreach (var item in items)
            {
                writer.WriteStartObject();
                writer.WriteString("difference", item.Difference.Id);
                writer.WriteString("element", item.Difference.Difference.Id.ToString());
                WriteMessage(writer, item.Reason);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }
    }

    /// <summary>A side as a property of the current object.</summary>
    public static void WriteSide(Utf8JsonWriter writer, string name, ComparisonSide side)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(side);
        writer.WriteStartObject(name);
        writer.WriteString("type", side.ServerVersion is null ? "package" : "database");
        writer.WriteString("name", side.Name);
        writer.WriteNumber("postgresVersion", side.PostgresVersion);
        if (side.Version is { } version)
        {
            writer.WriteString("version", version);
        }

        if (side.ServerVersion is { } serverVersion)
        {
            writer.WriteString("serverVersion", serverVersion);
        }

        if (side.ServerVersion is null)
        {
            writer.WriteStartArray("references");
            foreach (var reference in side.References)
            {
                writer.WriteStartObject();
                writer.WriteString("kind", JsonNamingPolicy.CamelCase.ConvertName(reference.Kind.ToString()));
                writer.WriteString("name", reference.Name);
                WriteOptional("version", reference.Version);
                writer.WriteString("mode", JsonNamingPolicy.CamelCase.ConvertName(reference.Mode.ToString()));
                WriteOptional("nuGetId", reference.NuGetId);
                WriteOptional("requiredBy", reference.RequiredBy);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        void WriteOptional(string member, string? value)
        {
            if (value is not null)
            {
                writer.WriteString(member, value);
            }
        }

        writer.WriteEndObject();
    }

    /// <summary>A message for Markdown. A name can have signs that it reads.</summary>
    /// <param name="message">What to say.</param>
    public string Escape(Message message)
    {
        var result = new StringBuilder();
        foreach (var character in OneLine(Render(message)))
        {
            if (SpecialInMarkdown.Contains(character, StringComparison.Ordinal))
            {
                result.Append('\\');
            }

            result.Append(character);
        }

        return result.ToString();
    }

    private static string OneLine(string text) => string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private string Render(Message message) => catalog.Render(message, culture);
}
