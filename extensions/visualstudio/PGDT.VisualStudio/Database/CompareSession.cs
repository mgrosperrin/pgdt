using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PGDT.VisualStudio.Database;

/// <summary>A file *.pgcompare.json: what a comparison is about, without any secret. VS Code reads and writes the same.</summary>
internal sealed record CompareSession(Side? Source, Side? Target, OptionValues Options, IReadOnlyCollection<string> Excluded)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Writes the paths from the folder of the file, so a repository can have it.</summary>
    public string Write(string file)
    {
        var session = new JsonObject { ["schemaVersion"] = 1 };
        foreach (var (name, side) in new[] { ("source", Source), ("target", Target) })
        {
            if (side is not null)
            {
                session[name] = side.Connection is { } connection ? new JsonObject { ["type"] = side.Type, ["name"] = connection.Name }
                    : new JsonObject { ["type"] = side.Type, ["path"] = Relative(file, side.Path) };
            }
        }

        session["options"] = Options.ToSession();
        session["excluded"] = new JsonArray([.. Excluded.OrderBy(id => id, StringComparer.Ordinal).Select(id => (JsonNode?)id)]);
        return session.ToJsonString(Json).Replace("\r\n", "\n") + "\n";
    }

    /// <summary>Reads a file that anyone could have written. Nothing when it is something else.</summary>
    /// <param name="file">Its path.</param>
    /// <param name="text">What it has.</param>
    /// <param name="connections">A connection that this computer does not have stays empty.</param>
    public static CompareSession? Read(string file, string text, Connections connections)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }

        if (node is not JsonObject session || TextOf(session["schemaVersion"]) != "1")
        {
            return null;
        }

        var options = new OptionValues();
        options.ReadSession(session["options"] as JsonObject ?? []);
        return new(ReadSide(session["source"]), ReadSide(session["target"]), options,
            [.. (session["excluded"] as JsonArray ?? []).Select(TextOf).OfType<string>().Where(id => Regex.IsMatch(id, "^[0-9a-f]{16}$"))]);

        Side? ReadSide(JsonNode? value) => value is not JsonObject side ? null : (TextOf(side["type"]), TextOf(side["path"]), TextOf(side["name"])) switch
        {
            (Side.ConnectionType, _, { } name) => connections.Named(name) is { } connection ? Side.Of(connection) : null,
            (Side.ProjectType or Side.PackageType, { } path, _) => PathOf(path) is { } full ? new(TextOf(side["type"])!, full) : null,
            _ => null,
        };

        string? PathOf(string path)
        {
            try
            {
                var full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, path));
                // A file from somewhere else must not make Windows say who the person is to another computer.
                return IsRemote(full) && !IsRemote(file) ? null : full;
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
            {
                return null;
            }
        }
    }

    private static bool IsRemote(string path) => path.StartsWith(@"\\", StringComparison.Ordinal);

    private static string? TextOf(JsonNode? value) => value is JsonValue ? value.ToString() : null;

    private static string Relative(string file, string path)
    {
        // A path on another disk stays complete.
        var relative = new Uri(file).MakeRelativeUri(new(path));
        return relative.IsAbsoluteUri ? path : Uri.UnescapeDataString(relative.ToString());
    }
}
