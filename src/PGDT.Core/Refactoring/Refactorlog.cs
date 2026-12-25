using System.Collections.Immutable;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;

namespace PGDT.Core.Refactoring;

/// <summary>What an operation of a Refactorlog does.</summary>
public enum RefactorOperationKind
{
    /// <summary>Something has another name, in the same place.</summary>
    Rename,

    /// <summary>Something goes to another schema, with the same name.</summary>
    MoveSchema,
}

/// <summary>A new name for something that a database can already have.</summary>
/// <param name="Id">Tells apart the operations of several files.</param>
/// <param name="Time">When it was recorded.</param>
/// <param name="Kind">What it does.</param>
/// <param name="From">
/// The old id, with the names that everything had at that time. Its kind can also be an <see cref="Kinds.IPartRenamer.PartKind"/>.
/// </param>
/// <param name="To">The new id.</param>
public sealed record RefactorOperation(Guid Id, DateTimeOffset Time, RefactorOperationKind Kind, ElementId From, ElementId To)
{
    /// <summary>Records a new name now.</summary>
    /// <exception cref="ArgumentException">This is not one operation.</exception>
    public static RefactorOperation Create(ElementId from, ElementId to, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var kind = KindOf(from, to) ?? throw new ArgumentException($"Not one operation: {from} to {to}.", nameof(to));

        // The file has seconds.
        var now = clock.GetUtcNow();
        return new(Guid.CreateVersion7(now), new(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero), kind, from, to);
    }

    /// <summary>The operation that gives a new id, or <see langword="null"/> when none can.</summary>
    public static RefactorOperationKind? KindOf(ElementId from, ElementId to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (from.Kind != to.Kind || from.Name.Parts.Length != to.Name.Parts.Length || from.Name.Equals(to.Name))
        {
            return null;
        }

        var (old, @new) = (from.Name.Parts, to.Name.Parts);
        return old[..^1].SequenceEqual(@new[..^1]) ? RefactorOperationKind.Rename
            : old.Length == 2 && old[1] == @new[1] ? RefactorOperationKind.MoveSchema
            : null;
    }
}

/// <summary>
/// The renames of a project, in order (ADR 0003). It says what happened to names, never what a database has: a comparison
/// decides what still has to be done.
/// </summary>
public sealed class Refactorlog
{
    /// <summary>The version of the format. It changes when a reader of the previous version would be wrong.</summary>
    public const int FormatVersion = 1;

    /// <summary>PGDT0020: a file is not a Refactorlog.</summary>
    public static readonly DiagnosticDescriptor InvalidFile = new("PGDT0020", DiagnosticSeverity.Error);

    /// <summary>PGDT0021: an operation that this version of PGDT does not know.</summary>
    public static readonly DiagnosticDescriptor UnknownOperation = new("PGDT0021", DiagnosticSeverity.Warning);

    /// <summary>PGDT0022: operations about elements that this version of PGDT cannot rename.</summary>
    public static readonly DiagnosticDescriptor UnknownKind = new("PGDT0022", DiagnosticSeverity.Warning);

    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private Refactorlog(ImmutableArray<RefactorOperation> operations) => Operations = operations;

    /// <summary>No operation.</summary>
    public static Refactorlog Empty { get; } = new([]);

    /// <summary>The operations, by time, and in the order of the file for the same time. An id is there once.</summary>
    public ImmutableArray<RefactorOperation> Operations { get; }

    /// <summary>Puts operations in order.</summary>
    public static Refactorlog Create(IEnumerable<RefactorOperation> operations) =>
        new([.. operations.OrderBy(operation => operation.Time).DistinctBy(operation => operation.Id)]);

    /// <summary>Puts several files together.</summary>
    public static Refactorlog Merge(IEnumerable<Refactorlog> logs) => Create(logs.SelectMany(log => log.Operations));

    /// <summary>One Diagnostic for each kind that nothing here can rename. Its operations stay: another version can.</summary>
    public IEnumerable<Diagnostic> FindUnknownKinds(ElementKindRegistry kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return Operations.Select(operation => operation.From.Kind).Distinct().Order(StringComparer.Ordinal)
            .Where(kind => kinds.FindRenamer(kind) is null && kinds.FindPart(kind) is null)
            .Select(kind => new Diagnostic(UnknownKind, null, CoreMessages.PGDT0022(kind)));
    }

    /// <summary>Reads a file.</summary>
    /// <param name="json">Its bytes.</param>
    /// <param name="path">What Diagnostics show.</param>
    /// <param name="diagnostics">Where to report what is wrong with it.</param>
    /// <returns><see langword="null"/> when it is not a Refactorlog.</returns>
    public static Refactorlog? Read(ReadOnlyMemory<byte> json, string path, DiagnosticBag diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        var location = SourceLocation.Create(path, Text.SourceText.From(""), new(0, 0));
        try
        {
            if (json.Span is [0xEF, 0xBB, 0xBF, ..])
            {
                json = json[3..];
            }

            using var document = JsonDocument.Parse(json, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var version = document.RootElement.GetProperty("formatVersion").GetInt32();
            if (version != FormatVersion)
            {
                diagnostics.Add(new(InvalidFile, location, CoreMessages.PGDT0020(CoreMessages.RefactorlogVersion(version, FormatVersion))));
                return null;
            }

            var operations = ImmutableArray.CreateBuilder<RefactorOperation>();
            foreach (var (item, index) in document.RootElement.GetProperty("operations").EnumerateArray().Select((item, index) => (item, index)))
            {
                if (item.GetProperty("operation").GetString() is var name && name is not ("rename" or "move-schema"))
                {
                    diagnostics.Add(new(UnknownOperation, location, CoreMessages.PGDT0021(name ?? "null", index)));
                    continue;
                }

                var kind = item.GetProperty("kind").GetString();
                if (!item.GetProperty("id").TryGetGuid(out var id)
                    || !item.GetProperty("time").TryGetDateTimeOffset(out var time)
                    || !ElementId.TryParse($"{kind}:{item.GetProperty("from").GetString()}", out var from)
                    || !ElementId.TryParse($"{kind}:{item.GetProperty("to").GetString()}", out var to)
                    || RefactorOperation.KindOf(from, to) is not { } operation
                    || (name == "rename") != (operation == RefactorOperationKind.Rename))
                {
                    diagnostics.Add(new(InvalidFile, location, CoreMessages.PGDT0020(CoreMessages.RefactorlogOperation(index))));
                    return null;
                }

                operations.Add(new(id, time.ToUniversalTime(), operation, from, to));
            }

            return Create(operations);
        }
        catch (JsonException exception)
        {
            diagnostics.Add(new(InvalidFile, location, CoreMessages.PGDT0020(CoreMessages.RefactorlogJson((exception.LineNumber ?? 0) + 1))));
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            diagnostics.Add(new(InvalidFile, location, CoreMessages.PGDT0020(CoreMessages.RefactorlogShape())));
        }

        return null;
    }

    /// <summary>Writes the file: one operation for each few lines, so that a merge of two branches is easy.</summary>
    public byte[] Write()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", FormatVersion);
            writer.WriteStartArray("operations");
            foreach (var operation in Operations)
            {
                writer.WriteStartObject();
                writer.WriteString("id", operation.Id);
                writer.WriteString("time", operation.Time.ToString(TimeFormat, CultureInfo.InvariantCulture));
                writer.WriteString("operation", operation.Kind == RefactorOperationKind.Rename ? "rename" : "move-schema");
                writer.WriteString("kind", operation.From.Kind);
                writer.WriteString("from", operation.From.ToDisplay());
                writer.WriteString("to", operation.To.ToDisplay());
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }
}
