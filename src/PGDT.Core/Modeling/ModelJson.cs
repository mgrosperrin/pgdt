using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using PGDT.Text;

namespace PGDT.Core.Modeling;

/// <summary>
/// The JSON form of a Model. The same Model always gives the same bytes: UTF-8, LF line endings, everything sorted.
/// </summary>
public static class ModelJson
{
    /// <summary>The version of the format. It changes when a reader of the previous version would be wrong.</summary>
    public const int FormatVersion = 1;

    private const int MaxDepth = 1000;

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        MaxDepth = MaxDepth,
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Writes a Model.</summary>
    public static byte[] Serialize(Model model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", FormatVersion);
            writer.WriteStartArray("elements");
            foreach (var element in model.Elements)
            {
                Write(writer, element);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("dependencies");
            foreach (var dependency in model.Dependencies.Dependencies)
            {
                Write(writer, dependency);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        buffer.Write("\n"u8);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Reads a Model.</summary>
    /// <exception cref="JsonException">The content is not a Model that this version can read.</exception>
    public static Model Deserialize(ReadOnlyMemory<byte> json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth });
        try
        {
            var root = document.RootElement;
            var version = root.GetProperty("formatVersion").GetInt32();
            if (version != FormatVersion)
            {
                throw new JsonException($"Unknown version of the Model format: {version}");
            }

            var builder = new ModelBuilder();
            foreach (var item in root.GetProperty("elements").EnumerateArray())
            {
                var id = ReadId(item, "id");
                if (builder.Contains(id))
                {
                    throw new JsonException($"The Model has two elements {id}.");
                }

                Read(item, builder.Element(id));
            }

            foreach (var item in root.GetProperty("dependencies").EnumerateArray())
            {
                builder.Add(new(
                    ReadId(item, "dependent"),
                    ReadId(item, "dependsOn"),
                    item.TryGetProperty("kind", out var kind) ? ReadDependencyKind(kind.GetString()) : DependencyKind.Normal,
                    item.TryGetProperty("isBreakable", out var isBreakable) && isBreakable.GetBoolean(),
                    ReadLocation(item, "location")));
            }

            return builder.Build();
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new JsonException($"The Model is not valid: {exception.Message}", exception);
        }
    }

    /// <summary>Writes a value: also used by the other JSON outputs that show property values.</summary>
    public static void Write(Utf8JsonWriter writer, PropertyValue value)
    {
        ArgumentNullException.ThrowIfNull(writer);
        switch (value)
        {
            case PropertyValue.Flag flag:
                writer.WriteBooleanValue(flag.Value);
                break;
            case PropertyValue.Number number:
                writer.WriteNumberValue(number.Value);
                break;
            case PropertyValue.Text text:
                writer.WriteStringValue(text.Value);
                break;
            case PropertyValue.Sql sql:
                writer.WriteStartObject();
                writer.WriteString("$sql", sql.Value);
                writer.WriteEndObject();
                break;
            case PropertyValue.Reference reference:
                writer.WriteStartObject();
                writer.WriteString("$ref", reference.Value.ToString());
                writer.WriteEndObject();
                break;
            case PropertyValue.List list:
                writer.WriteStartArray();
                foreach (var item in list.Items)
                {
                    Write(writer, item);
                }

                writer.WriteEndArray();
                break;
            case PropertyValue.Map map:
                writer.WriteStartObject();
                foreach (var (name, item) in map.Entries)
                {
                    writer.WritePropertyName(name);
                    Write(writer, item);
                }

                writer.WriteEndObject();
                break;
        }
    }

    /// <summary>Writes a location as a property, or nothing when there is none.</summary>
    internal static void WriteLocation(Utf8JsonWriter writer, string name, SourceLocation? location)
    {
        if (location is null)
        {
            return;
        }

        writer.WriteStartObject(name);
        writer.WriteString("path", location.Path);
        writer.WriteNumber("offset", location.Span.Start);
        writer.WriteNumber("length", location.Span.Length);
        writer.WriteNumber("line", location.Lines.Start.Line + 1);
        writer.WriteNumber("column", location.Lines.Start.Character + 1);
        writer.WriteNumber("endLine", location.Lines.End.Line + 1);
        writer.WriteNumber("endColumn", location.Lines.End.Character + 1);
        writer.WriteEndObject();
    }

    private static void Write(Utf8JsonWriter writer, Element element)
    {
        writer.WriteStartObject();
        writer.WriteString("id", element.Id.ToString());
        if (element.Comment is not null)
        {
            writer.WriteString("comment", element.Comment);
        }

        if (element.ImpliedBy is not null)
        {
            writer.WriteString("impliedBy", element.ImpliedBy.ToString());
        }

        if (element.Provider is not null)
        {
            writer.WriteStartObject("provider");
            writer.WriteString("kind", element.Provider.Kind == ElementProviderKind.Reference ? "reference" : "catalogPack");
            writer.WriteString("name", element.Provider.Name);
            writer.WriteEndObject();
        }

        WriteLocation(writer, "origin", element.Origin);
        if (element.Values.Count > 0)
        {
            writer.WriteStartObject("properties");
            foreach (var (name, value) in element.Values)
            {
                writer.WritePropertyName(name);
                Write(writer, value);
            }

            writer.WriteEndObject();
        }

        if (element.Children.Length > 0)
        {
            writer.WriteStartArray("children");
            foreach (var child in element.Children)
            {
                Write(writer, child);
            }

            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    private static void Write(Utf8JsonWriter writer, Dependency dependency)
    {
        writer.WriteStartObject();
        writer.WriteString("dependent", dependency.Dependent.ToString());
        writer.WriteString("dependsOn", dependency.DependsOn.ToString());
        if (dependency.Kind != DependencyKind.Normal)
        {
            writer.WriteString("kind", dependency.Kind == DependencyKind.Automatic ? "automatic" : "soft");
        }

        if (dependency.IsBreakable)
        {
            writer.WriteBoolean("isBreakable", true);
        }

        WriteLocation(writer, "location", dependency.Location);
        writer.WriteEndObject();
    }

    private static void Read(JsonElement json, ElementBuilder element)
    {
        element.Comment = json.TryGetProperty("comment", out var comment) ? comment.GetString() : null;
        element.ImpliedBy = json.TryGetProperty("impliedBy", out _) ? ReadId(json, "impliedBy") : null;
        element.Origin = ReadLocation(json, "origin");
        if (json.TryGetProperty("provider", out var provider))
        {
            element.Provider = new(
                provider.GetProperty("kind").GetString() switch
                {
                    "reference" => ElementProviderKind.Reference,
                    "catalogPack" => ElementProviderKind.CatalogPack,
                    var other => throw new JsonException($"Unknown provider kind: {other}"),
                },
                provider.GetProperty("name").GetString() ?? "");
        }

        if (json.TryGetProperty("properties", out var properties))
        {
            foreach (var property in properties.EnumerateObject())
            {
                element.SetValue(property.Name, ReadValue(property.Value));
            }
        }

        if (json.TryGetProperty("children", out var children))
        {
            foreach (var child in children.EnumerateArray())
            {
                var id = ReadId(child, "id");
                if (element.HasChild(id))
                {
                    throw new JsonException($"The Model has two elements {id}.");
                }

                Read(child, element.Child(id));
            }
        }
    }

    private static PropertyValue ReadValue(JsonElement json) => json.ValueKind switch
    {
        JsonValueKind.True => new PropertyValue.Flag(true),
        JsonValueKind.False => new PropertyValue.Flag(false),
        JsonValueKind.Number => new PropertyValue.Number(json.GetInt64()),
        JsonValueKind.String => new PropertyValue.Text(json.GetString()!),
        JsonValueKind.Array => new PropertyValue.List([.. json.EnumerateArray().Select(ReadValue)]),
        JsonValueKind.Object when json.TryGetProperty("$sql", out var sql) => new PropertyValue.Sql(sql.GetString()!),
        JsonValueKind.Object when json.TryGetProperty("$ref", out _) => new PropertyValue.Reference(ReadId(json, "$ref")),
        JsonValueKind.Object => new PropertyValue.Map(json.EnumerateObject()
            .Select(property => KeyValuePair.Create(property.Name, ReadValue(property.Value)))),
        var other => throw new JsonException($"Unexpected value in the Model: {other}"),
    };

    private static ElementId ReadId(JsonElement json, string name) => ElementId.Parse(json.GetProperty(name).GetString() ?? "");

    private static DependencyKind ReadDependencyKind(string? kind) => kind switch
    {
        "automatic" => DependencyKind.Automatic,
        "soft" => DependencyKind.Soft,
        _ => throw new JsonException($"Unknown dependency kind: {kind}"),
    };

    private static SourceLocation? ReadLocation(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var location))
        {
            return null;
        }

        return new(
            location.GetProperty("path").GetString() ?? "",
            new TextSpan(Number("offset"), Number("length")),
            new(new(Number("line") - 1, Number("column") - 1), new(Number("endLine") - 1, Number("endColumn") - 1)));

        int Number(string property) => location.GetProperty(property).GetInt32();
    }
}
