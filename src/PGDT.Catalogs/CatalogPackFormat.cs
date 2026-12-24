using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using PGDT.Core.Modeling;

namespace PGDT.Catalogs;

/// <summary>
/// The file format of packs: JSON with one object per line, sorted, so that the same content gives the same bytes and
/// a change is readable in a diff.
/// </summary>
/// <remarks>
/// A name in <c>pg_catalog</c> has no schema. In the pack of an extension, the schema that the user chooses is written
/// <c>@</c>, and that of an extension it needs <c>@cube</c>.
/// </remarks>
public static class CatalogPackFormat
{
    /// <summary>The version of the format. It changes when a reader of the previous version would be wrong.</summary>
    public const int Version = 1;

    /// <summary>The schema of an extension, until it is known.</summary>
    internal const string OwnSchema = "@";

    private static readonly CatalogPackJson Json = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters =
        {
            new QualifiedNameConverter(),
            new JsonStringEnumConverter<CatalogTypeKind>(JsonNamingPolicy.CamelCase),
            new JsonStringEnumConverter<CatalogRoutineKind>(JsonNamingPolicy.CamelCase),
            new JsonStringEnumConverter<CatalogArgumentMode>(JsonNamingPolicy.CamelCase),
            new JsonStringEnumConverter<CatalogVolatility>(JsonNamingPolicy.CamelCase),
            new JsonStringEnumConverter<CatalogParallelSafety>(JsonNamingPolicy.CamelCase),
            new JsonStringEnumConverter<CatalogCastContext>(JsonNamingPolicy.CamelCase),
            new JsonStringEnumConverter<CatalogRelationKind>(JsonNamingPolicy.CamelCase),
        },
    });

    /// <summary>Reads a pack.</summary>
    /// <param name="stream">The content.</param>
    /// <param name="schema">
    /// Where the extension is installed. Not needed for PostgreSQL itself or an extension with a fixed schema.
    /// </param>
    /// <param name="requiredSchemas">Where the extensions it needs are, when that is somewhere else.</param>
    /// <exception cref="JsonException">The content is not a pack that this version can read.</exception>
    public static CatalogPack Read(Stream stream, string? schema = null, IReadOnlyDictionary<string, string>? requiredSchemas = null)
    {
        return Read(stream, name => name == OwnSchema
            ? schema ?? "public"
            : requiredSchemas?.GetValueOrDefault(name[1..]) ?? schema ?? "public");
    }

    /// <summary>Reads a pack as <see cref="CatalogPackExtractor"/> gives it, ready for <see cref="Write"/>.</summary>
    internal static CatalogPack ReadForEditing(Stream stream) => Read(stream, name => name);

    private static CatalogPack Read(Stream stream, Func<string, string> mapSchema)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var text = new MemoryStream();
        stream.CopyTo(text);
        return new(new CatalogPackReader(mapSchema).Read(text.GetBuffer().AsSpan(0, (int)text.Length)));
    }

    /// <summary>A name as <see cref="Write"/> writes it.</summary>
    internal static QualifiedName ParseName(string text, Func<string, string> mapSchema)
    {
        // No operator contains a dot, so the first dot always ends the schema.
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        var schema = dot < 0 ? CatalogPack.SystemSchema : text[..dot];
        return new(schema.StartsWith(OwnSchema, StringComparison.Ordinal) ? mapSchema(schema) : schema, text[(dot + 1)..]);
    }

    /// <summary>Writes a pack read by <see cref="CatalogPackExtractor"/>.</summary>
    public static void Write(CatalogPack pack, Stream stream)
    {
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentNullException.ThrowIfNull(stream);
        var content = pack.Content;
        var text = new StringBuilder("{\n\"formatVersion\":").Append(System.Globalization.CultureInfo.InvariantCulture, $"{Version}");
        text.Append(",\n\"content\":{\n\"info\":").Append(JsonSerializer.Serialize(content.Info, Json.CatalogPackInfo));
        AddList("types", content.Types, Json.CatalogType);
        AddList("routines", content.Routines, Json.CatalogRoutine);
        AddList("operators", content.Operators, Json.CatalogOperator);
        AddList("casts", content.Casts, Json.CatalogCast);
        AddList("relations", content.Relations, Json.CatalogRelation);
        AddList("operatorClasses", content.OperatorClasses, Json.CatalogOperatorClass);
        text.Append(",\n\"names\":").Append(JsonSerializer.Serialize(content.Names, Json.Names));
        text.Append("\n}\n}\n");
        stream.Write(Encoding.UTF8.GetBytes(text.ToString()));

        // Sorted by its own text, an object always has the same place.
        void AddList<T>(string name, ImmutableArray<T> items, JsonTypeInfo<T> type) => text
            .Append(System.Globalization.CultureInfo.InvariantCulture, $",\n\"{name}\":[")
            .AppendJoin(',', items.Select(item => JsonSerializer.Serialize(item, type)).Order(StringComparer.Ordinal).Select(item => "\n" + item))
            .Append(']');
    }

    private sealed class QualifiedNameConverter : JsonConverter<QualifiedName>
    {
        public override QualifiedName Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, QualifiedName value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Parts[0] == CatalogPack.SystemSchema && !value.Name.Contains('.', StringComparison.Ordinal)
                ? value.Name
                : value.Parts[0].Contains('.', StringComparison.Ordinal)
                    ? throw new NotSupportedException($"A pack cannot have the schema {value.Parts[0]}: its name has a dot.")
                    : $"{value.Parts[0]}.{value.Name}");
    }
}

/// <summary>Only used to write: <see cref="CatalogPackReader"/> reads.</summary>
[JsonSerializable(typeof(CatalogPackInfo))]
[JsonSerializable(typeof(CatalogType))]
[JsonSerializable(typeof(CatalogRoutine))]
[JsonSerializable(typeof(CatalogOperator))]
[JsonSerializable(typeof(CatalogCast))]
[JsonSerializable(typeof(CatalogRelation))]
[JsonSerializable(typeof(CatalogOperatorClass))]
[JsonSerializable(typeof(ImmutableSortedDictionary<CatalogNameKind, ImmutableArray<QualifiedName>>), TypeInfoPropertyName = "Names")]
[SuppressMessage("ApiDesign", "RS0030", Justification = "The other part of the class comes from the generator of System.Text.Json.")]
internal sealed partial class CatalogPackJson : JsonSerializerContext;
