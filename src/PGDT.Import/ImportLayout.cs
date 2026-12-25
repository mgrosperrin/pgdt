using System.Text;
using PGDT.Core.Modeling;

namespace PGDT.Import;

/// <summary>Where the scripts of an imported project go.</summary>
public enum ImportLayout
{
    /// <summary><c>app/Tables/orders.sql</c>.</summary>
    BySchemaKind,

    /// <summary><c>Tables/app.orders.sql</c>.</summary>
    ByKind,

    /// <summary><c>app/orders.sql</c>.</summary>
    BySchema,
}

/// <summary>Gives each element the path of its script. The same database always gives the same paths.</summary>
internal sealed class ScriptPaths(ImportLayout layout, Func<string, bool>? isTaken = null)
{
    // Windows gives these names to devices, and MSBuild does not look in the others.
    private static readonly HashSet<string> Reserved = new(["con", "prn", "aux", "nul", "bin", "obj", .. Enumerable.Range(1, 9).SelectMany(number => new[] { $"com{number}", $"lpt{number}" })], StringComparer.OrdinalIgnoreCase);

    // Two names can differ only by capitals, which many file systems do not see.
    private readonly Dictionary<string, (string Kind, QualifiedName Name)> _owners = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The path for an element. Functions of the same name share one.</summary>
    public string PathOf(ElementId id)
    {
        var folder = FolderOf(id.Kind);
        var (schema, name) = id.Name.Parts.Length > 1 ? (id.Name.Parts[0], string.Join('.', id.Name.Parts.Skip(1))) : (null, id.Name.Name);
        var path = id.Kind == "schema" && layout != ImportLayout.ByKind ? $"{Safe(name)}/{Safe(name)}"
            : schema is null ? $"{folder}/{Safe(name)}"
            : layout switch
            {
                ImportLayout.ByKind => $"{folder}/{Safe($"{schema}.{name}")}",
                ImportLayout.BySchema => $"{Safe(schema)}/{Safe(name)}",
                _ => $"{Safe(schema)}/{folder}/{Safe(name)}",
            };
        for (var number = 1; ; number++)
        {
            var candidate = number == 1 ? $"{path}.sql" : $"{path}-{number}.sql";
            var owner = (id.Kind, id.Name);
            if (isTaken?.Invoke(candidate) == true)
            {
                continue;
            }

            if (_owners.TryAdd(candidate, owner) || _owners[candidate] == owner)
            {
                return candidate;
            }
        }
    }

    /// <summary><c>materialized-view</c> gives <c>MaterializedViews</c>.</summary>
    private static string FolderOf(string kind)
    {
        var name = string.Concat(kind.Split('-').Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
        return name.EndsWith('s') ? name : name.EndsWith('y') ? name[..^1] + "ies" : name + "s";
    }

    private static string Safe(string name)
    {
        // The same characters everywhere: a project goes from one system to another.
        var result = new StringBuilder();
        foreach (var character in name)
        {
            result.Append(char.IsControl(character) || character is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' or '%' or ';' or '$' or '@' ? '_' : character);
        }

        var text = result.ToString().TrimEnd(' ', '.');
        return text.Length == 0 || text[0] is '.' or ' ' || Reserved.Contains(text.Split('.')[0]) ? $"_{text}" : text;
    }
}
