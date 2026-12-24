using System.Collections.Immutable;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PGDT.Templates;

/// <summary>Writes the templates of <c>dotnet new</c>: a folder for each one, with <c>.template.config/template.json</c>.</summary>
public static class DotNetNewGenerator
{
    private const string Identifier = "identifier";

    /// <summary>The words that cannot be the name of a schema or of an extension without quotes, in any version.</summary>
    internal const string ReservedWords = """
        all analyse analyze and any array as asc asymmetric authorization binary both case cast check collate
        collation column concurrently constraint create cross current_catalog current_date current_role current_schema
        current_time current_timestamp current_user default deferrable desc distinct do else end except false fetch
        for foreign freeze from full grant group having ilike in initially inner intersect into is isnull join lateral
        leading left like limit localtime localtimestamp natural not notnull null offset on only or order outer
        overlaps placing primary references returning right select session_user similar some symmetric system_user
        table tablesample then to trailing true union unique user using variadic verbose when where window with
        """;

    // Names are for people: keep their letters readable.
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Writes the templates.</summary>
    /// <param name="templates">The catalog.</param>
    /// <param name="folder">Where to write.</param>
    /// <param name="sdkVersion">The version of <c>PGDT.Sdk</c> that new projects use.</param>
    public static void Write(ImmutableArray<Template> templates, string folder, string sdkVersion)
    {
        foreach (var template in templates)
        {
            foreach (var (name, content) in template.Files)
            {
                WriteFile(Path.Combine(folder, template.Id, name), content.Replace("{{sdkVersion}}", sdkVersion, StringComparison.Ordinal));
            }

            var configuration = Path.Combine(folder, template.Id, ".template.config");
            WriteFile(Path.Combine(configuration, "template.json"), Configuration(template).ToJsonString(Json) + "\n");
            foreach (var (culture, texts) in template.Translations)
            {
                WriteFile(Path.Combine(configuration, "localize", $"templatestrings.{culture}.json"), Translation(texts).ToJsonString(Json) + "\n");
            }
        }
    }

    private static JsonObject Configuration(Template template)
    {
        var isProject = template.Kind == Template.ProjectKind;
        var symbols = new JsonObject();
        AddIdentifier(symbols, "name", "name");
        foreach (var parameter in template.Parameters)
        {
            symbols[parameter.Name] = new JsonObject
            {
                ["type"] = "parameter",
                ["datatype"] = parameter.Choices is null ? "string" : "choice",
                ["description"] = parameter.Description,
                ["defaultValue"] = parameter.Default,
                ["replaces"] = $"{{{{{parameter.Name}}}}}",
            };
            if (parameter.Choices is { } choices)
            {
                symbols[parameter.Name]!["choices"] = new JsonArray([.. choices.Select(choice => new JsonObject { ["choice"] = choice })]);
            }

            AddIdentifier(symbols, parameter.Name, parameter.Name);
        }

        return new JsonObject
        {
            ["$schema"] = "https://json.schemastore.org/template",
            ["author"] = "PGDT contributors",
            ["classifications"] = new JsonArray("Database", "PostgreSQL"),
            ["identity"] = $"PGDT.Templates.{template.Id}",
            ["name"] = template.Name,
            ["description"] = template.Description,
            ["shortName"] = $"pgdt-{template.Id}",
            ["tags"] = new JsonObject { ["type"] = isProject ? "project" : "item" },
            ["sourceName"] = "{{name}}",
            ["defaultName"] = template.DefaultName,
            // Without a name, a project takes the one of the folder, but a script does not: it is not about its folder.
            ["preferDefaultName"] = !isProject,
            // A project gets its own folder when the user gives a name, a script goes where the user is.
            ["preferNameDirectory"] = isProject,
            ["symbols"] = symbols,
            ["forms"] = new JsonObject
            {
                // Quotes a name that PostgreSQL would otherwise not read, or read in lower case.
                [Identifier] = new JsonObject { ["identifier"] = "chain", ["steps"] = new JsonArray("doubleQuotes", "quote") },
                ["doubleQuotes"] = new JsonObject { ["identifier"] = "replace", ["pattern"] = "\"", ["replacement"] = "\"\"" },
                ["quote"] = new JsonObject
                {
                    ["identifier"] = "replace",
                    ["pattern"] = $"^(?!(?!(?:{string.Join('|', ReservedWords.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))})$)[a-z_][a-z0-9_]*$)(.*)$",
                    ["replacement"] = "\"$1\"",
                },
            },
        };
    }

    private static void AddIdentifier(JsonObject symbols, string name, string source) =>
        symbols[name + "Identifier"] = new JsonObject
        {
            ["type"] = "derived",
            ["valueSource"] = source,
            ["valueTransform"] = Identifier,
            ["replaces"] = $"{{{{{name}:{Identifier}}}}}",
        };

    private static JsonObject Translation(TemplateTexts texts)
    {
        var strings = new JsonObject();
        if (texts.Name is not null)
        {
            strings["name"] = texts.Name;
        }

        if (texts.Description is not null)
        {
            strings["description"] = texts.Description;
        }

        foreach (var (parameter, description) in texts.Parameters ?? ImmutableSortedDictionary<string, string>.Empty)
        {
            strings[$"symbols/{parameter}/description"] = description;
        }

        return strings;
    }

    private static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
