using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;

namespace PGDT.Comparison;

/// <summary>What one side of a comparison is.</summary>
/// <param name="Name">The name of the Package, or where the database is.</param>
/// <param name="PostgresVersion">The major version that the Package is for, or that the server has.</param>
/// <param name="Version">The version of the Package; <see langword="null"/> for a database.</param>
/// <param name="ServerVersion">The version of the server; <see langword="null"/> for a Package.</param>
public sealed record ComparisonSide(string Name, int PostgresVersion, string? Version = null, string? ServerVersion = null)
{
    /// <summary>What it is, for people.</summary>
    public Message Description => ServerVersion is null
        ? ComparisonMessages.SidePackage(Name, Version ?? "", PostgresVersion)
        : ComparisonMessages.SideDatabase(Name, ServerVersion);
}

/// <summary>Writes a comparison for people or for programs, in the language the entry point was asked for.</summary>
public sealed class ComparisonReport(IMessageCatalog catalog, CultureInfo culture, ComparisonSide source, ComparisonSide target, ModelComparison comparison)
{
    /// <summary>The version of <see cref="ToJson"/>. It changes when a reader of the previous version would be wrong.</summary>
    public const int JsonSchemaVersion = 1;

    private const string SpecialInMarkdown = @"\`*_{}[]<>#|~";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>For a terminal: one line for each Difference, and its details below.</summary>
    public string ToText()
    {
        var text = new StringBuilder();
        foreach (var line in (string[])[Render(ComparisonMessages.ReportSource(source.Description)), Render(ComparisonMessages.ReportTarget(target.Description)), "", Render(Summary)])
        {
            text.Append(line).Append('\n');
        }

        foreach (var (title, items) in Sections())
        {
            text.Append('\n').Append(Render(title)).Append('\n');
            Write(items, 1);
        }

        return text.ToString();

        void Write(IEnumerable<Item> items, int level)
        {
            foreach (var item in items)
            {
                text.Append(' ', level * 2).Append(item.Sign).Append(OneLine(Render(item.Message))).Append('\n');
                Write(item.Details, level + 1);
            }
        }
    }

    /// <summary>For a comment on a pull request or a report of a build.</summary>
    public string ToMarkdown()
    {
        var text = new StringBuilder($"# {Escape(ComparisonMessages.ReportTitle())}\n\n");
        text.Append("- ").Append(Escape(ComparisonMessages.ReportSource(source.Description))).Append('\n');
        text.Append("- ").Append(Escape(ComparisonMessages.ReportTarget(target.Description))).Append("\n\n");
        text.Append(Escape(Summary)).Append('\n');
        foreach (var (title, items) in Sections())
        {
            text.Append("\n## ").Append(Escape(title)).Append("\n\n");
            Write(items, 0);
        }

        return text.ToString();

        void Write(IEnumerable<Item> items, int level)
        {
            foreach (var item in items)
            {
                text.Append(' ', level * 2).Append("- ").Append(Escape(item.Message)).Append('\n');
                Write(item.Details, level + 1);
            }
        }
    }

    /// <summary>For programs: <c>docs/schemas/compare-result.schema.json</c>. Only the texts depend on the culture.</summary>
    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", JsonSchemaVersion);
            Write(writer, "source", source);
            Write(writer, "target", target);
            writer.WriteStartObject("summary");
            writer.WriteNumber("create", Count(DifferenceKind.Create));
            writer.WriteNumber("alter", Count(DifferenceKind.Alter));
            writer.WriteNumber("rename", Renamed);
            writer.WriteNumber("drop", Count(DifferenceKind.Drop));
            writer.WriteNumber("unverifiable", comparison.Unverifiable.Length);
            writer.WriteEndObject();

            writer.WriteStartArray("differences");
            foreach (var difference in comparison.Differences)
            {
                Write(writer, difference);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("providedByReference");
            foreach (var provided in comparison.ProvidedByReference)
            {
                writer.WriteStartObject();
                writer.WriteString("element", provided.Element.Id.ToString());
                writer.WriteString("package", provided.Package);
                writer.WriteString("state", provided.IsMissingFromSource ? "missingFromSource" : provided.Target is null ? "missing" : provided.Difference is null ? "present" : "different");
                WriteMessage(writer, provided.Description);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("unverifiable");
            foreach (var item in comparison.Unverifiable)
            {
                writer.WriteStartObject();
                writer.WriteString("element", item.Element.ToString());
                Write(writer, item.Property);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length) + "\n";
    }

    private int Renamed => comparison.Differences.Count(item => item.Difference.IsRenamed);

    private Message Summary => comparison.Differences.IsEmpty
        ? ComparisonMessages.ReportNone()
        : ComparisonMessages.ReportSummary(
            comparison.Differences.Length, Count(DifferenceKind.Create), Count(DifferenceKind.Alter), Renamed, Count(DifferenceKind.Drop));

    private int Count(DifferenceKind kind) => comparison.Differences.Count(item => item.Difference.Kind == kind && !item.Difference.IsRenamed);

    private IEnumerable<(Message Title, IEnumerable<Item> Items)> Sections()
    {
        if (!comparison.Differences.IsEmpty)
        {
            yield return (ComparisonMessages.ReportDifferences(), comparison.Differences.Select(Describe));
        }

        if (!comparison.Unverifiable.IsEmpty)
        {
            yield return (ComparisonMessages.ReportUnverifiable(), comparison.Unverifiable.Select(item => new Item("", ComparisonMessages.ReportUnverifiableItem(
                item.Element, item.Property.Property.DisplayName, Normalize(item.Property, item.Property.Source)!, Normalize(item.Property, item.Property.Target)!), [])));
        }

        if (!comparison.ProvidedByReference.IsEmpty)
        {
            yield return (ComparisonMessages.ReportProvided(), comparison.ProvidedByReference.Select(item =>
                new Item("", item.Description, [.. item.Difference?.Properties.Select(property => new Item("", Describe(property), [])) ?? []])));
        }
    }

    private Item Describe(ReportedDifference item) => new(
        item.Difference.Kind switch
        {
            DifferenceKind.Create => "+ ",
            DifferenceKind.Drop => "- ",
            _ => "~ ",
        },
        item.Description,
        [
            .. item.Difference.Properties.Select(property => new Item("", Describe(property), [])),
            .. item.Risks.Select(risk => new Item("", ComparisonMessages.ReportRisk(risk.Description), [])),
            .. item.Children.Select(Describe),
        ]);

    private static Message Describe(PropertyDifference property)
    {
        var name = property.Property.DisplayName;
        return (Normalize(property, property.Target), Normalize(property, property.Source)) switch
        {
            (null, { } after) => ComparisonMessages.PropertyAdded(name, after),
            ({ } before, null) => ComparisonMessages.PropertyRemoved(name, before),
            var (before, after) => ComparisonMessages.PropertyChanged(name, before ?? "", after ?? ""),
        };
    }

    /// <summary>The usual way to write a value. A property that is true or false always has one.</summary>
    private static string? Normalize(PropertyDifference property, PropertyValue? value) =>
        value is not null ? ModelComparer.Normalizers.Normalize(property.Property, value)
        : (property.Source ?? property.Target) is PropertyValue.Flag ? "false"
        : null;

    private static void Write(Utf8JsonWriter writer, string name, ComparisonSide side)
    {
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

        writer.WriteEndObject();
    }

    private void Write(Utf8JsonWriter writer, ReportedDifference item)
    {
        var difference = item.Difference;
        writer.WriteStartObject();
        writer.WriteString("id", item.Id);
        writer.WriteString("kind", difference switch
        {
            { IsRenamed: true } => "rename",
            { Kind: DifferenceKind.Create } => "create",
            { Kind: DifferenceKind.Drop } => "drop",
            _ => "alter",
        });
        writer.WriteString("element", difference.Id.ToString());
        if (difference.RenamedFrom is { } previous)
        {
            writer.WriteString("renamedFrom", previous.ToString());
        }

        WriteMessage(writer, item.Description);
        writer.WriteStartArray("properties");
        foreach (var property in difference.Properties)
        {
            writer.WriteStartObject();
            Write(writer, property);
            WriteMessage(writer, Describe(property));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("risks");
        foreach (var risk in item.Risks)
        {
            writer.WriteStartObject();
            writer.WriteString("kind", JsonNamingPolicy.CamelCase.ConvertName(risk.Kind.ToString()));
            WriteMessage(writer, risk.Description);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("children");
        foreach (var child in item.Children)
        {
            Write(writer, child);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>The name of a property and its two values, into the current object.</summary>
    private static void Write(Utf8JsonWriter writer, PropertyDifference property)
    {
        writer.WriteString("property", property.Property.Name);
        WriteValue("before", property.Target);
        WriteValue("after", property.Source);

        void WriteValue(string name, PropertyValue? value)
        {
            if (value is null)
            {
                writer.WriteNull(name);
                return;
            }

            writer.WriteStartObject(name);
            writer.WritePropertyName("value");
            ModelJson.Write(writer, value);
            writer.WriteString("text", Normalize(property, value));
            writer.WriteEndObject();
        }
    }

    private void WriteMessage(Utf8JsonWriter writer, Message message)
    {
        DiagnosticFormatter.WriteMessage(writer, message);
        writer.WriteString("message", Render(message));
    }

    private string Escape(Message message)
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

    private sealed record Item(string Sign, Message Message, ImmutableArray<Item> Details);
}
