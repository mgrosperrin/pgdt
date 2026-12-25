using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PGDT.Templates;

/// <summary>
/// A template, whatever the tool that proposes it: <c>dotnet new</c> or an IDE. Its files have placeholders:
/// <c>{{name}}</c> is what the user gives as a name, <c>{{parameter}}</c> the value of a parameter, and
/// <c>{{parameter:identifier}}</c> this value as an SQL identifier, quoted when it must be.
/// </summary>
/// <param name="Name">What users see in a list.</param>
/// <param name="Description">What it creates, in a sentence.</param>
/// <param name="Kind">The kind of element that it defines, to group templates, or <see cref="ProjectKind"/> or <see cref="RefactorlogKind"/>.</param>
/// <param name="DefaultName">The name when the user gives none.</param>
/// <param name="Parameters">What the user can choose, besides the name.</param>
public sealed record Template(string Name, string Description, string Kind, string DefaultName, ImmutableArray<TemplateParameter> Parameters)
{
    /// <summary>The kind of a template that creates a project.</summary>
    public const string ProjectKind = "project";

    /// <summary>The kind of a template that creates a Refactorlog.</summary>
    public const string RefactorlogKind = "refactorlog";

    /// <summary>The name of its folder in the catalog.</summary>
    [JsonIgnore]
    public string Id { get; init; } = "";

    /// <summary>The files to create, by relative path. Paths also have placeholders.</summary>
    [JsonIgnore]
    public ImmutableSortedDictionary<string, string> Files { get; init; } = ImmutableSortedDictionary<string, string>.Empty;

    /// <summary>The texts that users see in other languages, by culture.</summary>
    [JsonIgnore]
    public ImmutableSortedDictionary<string, TemplateTexts> Translations { get; init; } = ImmutableSortedDictionary<string, TemplateTexts>.Empty;
}

/// <summary>A choice of the user.</summary>
/// <param name="Name">Its name in placeholders and on a command line.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Default">Its value when the user says nothing.</param>
/// <param name="Choices">The possible values, or nothing when all are.</param>
public sealed record TemplateParameter(string Name, string Description, string Default, ImmutableArray<string>? Choices = null);

/// <summary>The texts of a template in a language. One that is missing stays in English.</summary>
/// <param name="Name">See <see cref="Template.Name"/>.</param>
/// <param name="Description">See <see cref="Template.Description"/>.</param>
/// <param name="Parameters">The descriptions of the parameters, by name.</param>
public sealed record TemplateTexts(string? Name = null, string? Description = null, ImmutableSortedDictionary<string, string>? Parameters = null);

/// <summary>Reads the catalog: a folder for each template.</summary>
public static class TemplateCatalog
{
    /// <summary>
    /// Reads every template: <c>template.json</c>, its translations <c>template.(culture).json</c>, and either
    /// <c>content.sql</c>, a script that gets the name that the user chooses, or a folder <c>content</c>.
    /// </summary>
    /// <param name="folder">The folder of the catalog.</param>
    public static ImmutableArray<Template> Read(string folder) =>
        [.. Directory.GetDirectories(folder).Order(StringComparer.Ordinal).Select(ReadTemplate)];

    private static Template ReadTemplate(string folder)
    {
        var template = JsonSerializer.Deserialize(File.ReadAllText(Path.Combine(folder, "template.json")), TemplateJson.Default.Template)!;
        var content = Path.Combine(folder, "content");
        var files = Directory.Exists(content)
            ? Directory.GetFiles(content, "*", SearchOption.AllDirectories).Select(path => (Name: Path.GetRelativePath(content, path).Replace('\\', '/'), Path: path))
            : [(Name: "{{name}}.sql", Path: Path.Combine(folder, "content.sql"))];
        return template with
        {
            Id = Path.GetFileName(folder),
            Files = files.ToImmutableSortedDictionary(file => file.Name, file => File.ReadAllText(file.Path).ReplaceLineEndings("\n"), StringComparer.Ordinal),
            Translations = Directory.GetFiles(folder, "template.*.json").ToImmutableSortedDictionary(
                path => Path.GetFileNameWithoutExtension(path)["template.".Length..],
                path => JsonSerializer.Deserialize(File.ReadAllText(path), TemplateJson.Default.TemplateTexts)!,
                StringComparer.Ordinal),
        };
    }
}

[JsonSerializable(typeof(Template))]
[JsonSerializable(typeof(TemplateTexts))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip, RespectRequiredConstructorParameters = true)]
[SuppressMessage("ApiDesign", "RS0030", Justification = "The other part of the class comes from the generator of System.Text.Json.")]
internal sealed partial class TemplateJson : JsonSerializerContext;
