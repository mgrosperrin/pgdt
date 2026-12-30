using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Package;

namespace PGDT.Comparison;

/// <summary>What one side of a comparison is.</summary>
/// <param name="Name">The name of the Package, or where the database is.</param>
/// <param name="PostgresVersion">The major version that the Package is for, or that the server has.</param>
/// <param name="Version">The version of the Package; <see langword="null"/> for a database.</param>
/// <param name="ServerVersion">The version of the server; <see langword="null"/> for a Package.</param>
public sealed record ComparisonSide(string Name, int PostgresVersion, string? Version = null, string? ServerVersion = null)
{
    /// <summary>What the Package needs.</summary>
    public ImmutableArray<PackageReference> References { get; init; } = [];

    /// <summary>What it is, for people.</summary>
    public Message Description => ServerVersion is null
        ? ComparisonMessages.SidePackage(Name, Version ?? "", PostgresVersion)
        : ComparisonMessages.SideDatabase(Name, ServerVersion);
}

/// <summary>Writes a comparison for people or for programs, in the language the entry point was asked for.</summary>
public sealed class ComparisonReport(IMessageCatalog catalog, CultureInfo culture, ComparisonSide source, ComparisonSide target, ModelComparison comparison)
{
    private readonly ReportRenderer _renderer = new(catalog, culture);

    /// <summary>How to write the script of an element of the source, and of the target. Without it, the report for programs has no scripts.</summary>
    public (Func<Element, string> Source, Func<Element, string> Target)? Scripts { get; init; }

    private Message[] Sides => [ComparisonMessages.ReportSource(source.Description), ComparisonMessages.ReportTarget(target.Description)];

    /// <summary>For a terminal: one line for each Difference, and its details below.</summary>
    public string ToText() => _renderer.ToText(Sides, [Summary], Sections());

    /// <summary>For a comment on a pull request or a report of a build.</summary>
    public string ToMarkdown() => _renderer.ToMarkdown(ComparisonMessages.ReportTitle(), Sides, [Summary], Sections());

    /// <summary>
    /// For programs, as properties of the current object: <c>docs/schemas/compare-result.schema.json</c>. Only the texts
    /// depend on the culture.
    /// </summary>
    public void WriteJson(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ReportRenderer.WriteSide(writer, "source", source);
        ReportRenderer.WriteSide(writer, "target", target);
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
            Write(writer, difference, Scripts);
        }

        writer.WriteEndArray();
        writer.WriteStartArray("providedByReference");
        foreach (var provided in comparison.ProvidedByReference)
        {
            writer.WriteStartObject();
            writer.WriteString("element", provided.Element.Id.ToString());
            writer.WriteString("package", provided.Package);
            writer.WriteString("state", provided.IsMissingFromSource ? "missingFromSource" : provided.Target is null ? "missing" : provided.Difference is null ? "present" : "different");
            _renderer.WriteMessage(writer, provided.Description);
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
    }

    private int Renamed => comparison.Differences.Count(item => item.Difference.RenamedFrom is not null);

    private Message Summary => comparison.Differences.IsEmpty
        ? ComparisonMessages.ReportNone()
        : ComparisonMessages.ReportSummary(
            comparison.Differences.Length, Count(DifferenceKind.Create), Count(DifferenceKind.Alter), Renamed, Count(DifferenceKind.Drop));

    private int Count(DifferenceKind kind) => comparison.Differences.Count(item => item.Difference.Kind == kind && item.Difference.RenamedFrom is null);

    private IEnumerable<ReportSection> Sections()
    {
        if (!comparison.Differences.IsEmpty)
        {
            yield return new(ComparisonMessages.ReportDifferences(), comparison.Differences.Select(Describe));
        }

        if (!comparison.Unverifiable.IsEmpty)
        {
            yield return new(ComparisonMessages.ReportUnverifiable(), comparison.Unverifiable.Select(item => new ReportItem(ComparisonMessages.ReportUnverifiableItem(
                item.Element, item.Property.Property.DisplayName, Normalize(item.Property, item.Property.Source)!, Normalize(item.Property, item.Property.Target)!))));
        }

        if (!comparison.ProvidedByReference.IsEmpty)
        {
            yield return new(ComparisonMessages.ReportProvided(), comparison.ProvidedByReference.Select(item =>
                new ReportItem("", item.Description, [.. item.Difference?.Properties.Select(property => new ReportItem(Describe(property))) ?? []])));
        }
    }

    private static ReportItem Describe(ReportedDifference item) => new(
        item.Difference.Kind switch
        {
            DifferenceKind.Create => "+ ",
            DifferenceKind.Drop => "- ",
            _ => "~ ",
        },
        item.Description,
        [
            .. item.Difference.Properties.Select(property => new ReportItem(Describe(property))),
            .. item.Risks.Select(risk => new ReportItem(ComparisonMessages.ReportRisk(risk.Description))),
            .. item.Children.Select(Describe),
        ]);

    /// <summary>A property and its two values, for people.</summary>
    public static Message Describe(PropertyDifference property)
    {
        ArgumentNullException.ThrowIfNull(property);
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

    private void Write(Utf8JsonWriter writer, ReportedDifference item, (Func<Element, string> Source, Func<Element, string> Target)? scripts = null)
    {
        var difference = item.Difference;
        writer.WriteStartObject();
        writer.WriteString("id", item.Id);
        writer.WriteString("kind", difference switch
        {
            { RenamedFrom: not null } => "rename",
            { Kind: DifferenceKind.Create } => "create",
            { Kind: DifferenceKind.Drop } => "drop",
            _ => "alter",
        });
        writer.WriteString("element", difference.Id.ToString());
        if (difference.RenamedFrom is { } previous)
        {
            writer.WriteString("renamedFrom", previous.ToString());
        }

        _renderer.WriteMessage(writer, item.Description);
        writer.WriteStartArray("properties");
        foreach (var property in difference.Properties)
        {
            writer.WriteStartObject();
            Write(writer, property);
            _renderer.WriteMessage(writer, Describe(property));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("risks");
        foreach (var risk in item.Risks)
        {
            writer.WriteStartObject();
            writer.WriteString("kind", JsonNamingPolicy.CamelCase.ConvertName(risk.Kind.ToString()));
            _renderer.WriteMessage(writer, risk.Description);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("children");
        foreach (var child in item.Children)
        {
            Write(writer, child);
        }

        writer.WriteEndArray();
        if (scripts is { } write)
        {
            writer.WriteStartObject("scripts");
            writer.WriteString("before", difference.Target is { } before ? write.Target(before) : null);
            writer.WriteString("after", difference.Source is { } after ? write.Source(after) : null);
            writer.WriteEndObject();
        }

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
}
