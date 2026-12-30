using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PGDT.Templates;

/// <summary>
/// Writes the templates of Visual Studio, and adds their texts to the resources of its extension (docs/agents/visual-studio-extension.md).
/// </summary>
public static partial class VisualStudioGenerator
{
    /// <summary>The first id of the texts of templates in the resources. The lower ones are written by hand.</summary>
    internal const int FirstTextId = 1000;

    // A template has its picture. One of the image catalog of Visual Studio does not work here: the dialogs show their default icon.
    private const string Icon = "Icon.png";

    private static readonly XNamespace Schema = "http://schemas.microsoft.com/developer/vstemplate/2005";

    /// <summary>The groups of the dialog Add New Item: the folder, and the id of its name in the resources of the extension.</summary>
    private static readonly (string Folder, int NameId)[] Groups = [("General", 110), ("Tables", 111), ("Views", 112), ("Functions", 113), ("Types", 114)];

    private static readonly ImmutableDictionary<string, string> GroupOfKind = new Dictionary<string, string>
    {
        ["schema"] = "General",
        ["extension"] = "General",
        ["refactorlog"] = "General",
        ["table"] = "Tables",
        ["index"] = "Tables",
        ["sequence"] = "Tables",
        ["statistics"] = "Tables",
        ["trigger"] = "Tables",
        ["policy"] = "Tables",
        ["view"] = "Views",
        ["materialized-view"] = "Views",
        ["function"] = "Functions",
        ["procedure"] = "Functions",
        ["aggregate"] = "Functions",
        ["event-trigger"] = "Functions",
        ["composite-type"] = "Types",
        ["domain"] = "Types",
        ["enum"] = "Types",
        ["range-type"] = "Types",
        ["collation"] = "Types",
    }.ToImmutableDictionary();

    /// <summary>Writes the folders <c>ProjectTemplates</c> and <c>ItemTemplates</c>, and the resources with their texts.</summary>
    /// <param name="templates">The catalog.</param>
    /// <param name="folder">Where to write.</param>
    /// <param name="sdkVersion">The version of <c>PGDT.Sdk</c> that new projects use.</param>
    /// <param name="resources">The resources written by hand, <c>VSPackage.resx</c>. Their translations are next to them.</param>
    /// <param name="package">The GUID of the package that has the resources.</param>
    /// <param name="wizard">The full name of the assembly that has the class of <paramref name="wizardClass"/>.</param>
    /// <param name="wizardClass">The class that gives the name as an SQL identifier.</param>
    public static void Write(ImmutableArray<Template> templates, string folder, string sdkVersion, string resources, string package, string wizard, string wizardClass)
    {
        var order = templates.Select((template, index) => (template.Id, NameId: FirstTextId + (index * 2))).ToImmutableDictionary(pair => pair.Id, pair => pair.NameId);
        foreach (var (group, nameId) in Groups)
        {
            Save(new XElement("TemplateDir", new XAttribute("Version", "1.0.0"),
                Text("LocalizedName", package, nameId), new XElement("SortOrder", nameId)), Path.Combine(folder, "ItemTemplates", group, group + ".vstdir"));
        }

        foreach (var template in templates)
        {
            var isProject = template.Kind == Template.ProjectKind;
            var path = isProject
                ? Path.Combine(folder, "ProjectTemplates", template.Id)
                : Path.Combine(folder, "ItemTemplates", GroupOfKind[template.Kind], template.Id);
            // Visual Studio writes its own .gitignore, and would add ours to the project file.
            var files = template.Files.Where(file => !isProject || file.Key.EndsWith(".pgproj", StringComparison.Ordinal)).Select((file, index) => (Source: $"File{index}{Extension(file.Key)}", Target: Replace(template, file.Key, sdkVersion), Content: Replace(template, file.Value, sdkVersion))).ToList();
            foreach (var (source, _, content) in files)
            {
                WriteFile(Path.Combine(path, source), content);
            }

            using (var picture = typeof(VisualStudioGenerator).Assembly.GetManifestResourceStream(template.Kind + ".png") ?? throw new InvalidOperationException($"The kind {template.Kind} has no icon: see icons/draw.ps1."))
            using (var icon = File.Create(Path.Combine(path, Icon)))
            {
                picture.CopyTo(icon);
            }

            Save(isProject ? Project(template, order[template.Id], package, files.Single().Source) : Item(template, order[template.Id], package, wizard, wizardClass, files.ConvertAll(file => (file.Source, file.Target))),
                Path.Combine(path, template.Id + ".vstemplate"));
        }

        AddTexts(resources, Path.Combine(folder, Path.GetFileName(resources)), templates.SelectMany(template => new (int, string?)[] { (order[template.Id], template.Name), (order[template.Id] + 1, template.Description) }));
        foreach (var culture in templates.SelectMany(template => template.Translations.Keys).Distinct())
        {
            var name = Path.GetFileNameWithoutExtension(resources) + $".{culture}.resx";
            AddTexts(Path.Combine(Path.GetDirectoryName(resources)!, name), Path.Combine(folder, name), templates.Where(template => template.Translations.ContainsKey(culture))
                .SelectMany(template => new (int, string?)[] { (order[template.Id], template.Translations[culture].Name), (order[template.Id] + 1, template.Translations[culture].Description) }));
        }
    }

    private static XElement Project(Template template, int nameId, string package, string file) =>
        new(Schema + "VSTemplate", new XAttribute("Version", "3.0.0"), new XAttribute("Type", "Project"),
            Data(template, nameId, package,
                new XElement(Schema + "LanguageTag", "PostgreSQL"),
                new XElement(Schema + "PlatformTag", "Windows"), new XElement(Schema + "PlatformTag", "Linux"), new XElement(Schema + "PlatformTag", "macOS"),
                new XElement(Schema + "ProjectTypeTag", "Database"),
                new XElement(Schema + "CreateNewFolder", "true"),
                new XElement(Schema + "ProvideDefaultName", "true")),
            new XElement(Schema + "TemplateContent",
                new XElement(Schema + "Project", new XAttribute("File", file), new XAttribute("ReplaceParameters", "true"))));

    private static XElement Item(Template template, int nameId, string package, string wizard, string wizardClass, List<(string Source, string Target)> files) =>
        new(Schema + "VSTemplate", new XAttribute("Version", "3.0.0"), new XAttribute("Type", "Item"),
            Data(template, nameId, package,
                // The node above the groups shows all the templates.
                new XElement(Schema + "NumberOfParentCategoriesToRollUp", "1")),
            new XElement(Schema + "TemplateContent",
                files.Select(ProjectItem),
                new XElement(Schema + "CustomParameters", new XElement(Schema + "CustomParameter",
                    new XAttribute("Name", "$pgdtextension$"), new XAttribute("Value", Extension(template.Files.Keys.First()))))),
            new XElement(Schema + "WizardExtension", new XElement(Schema + "Assembly", wizard), new XElement(Schema + "FullClassName", wizardClass)));

    private static XElement ProjectItem((string Source, string Target) file) =>
        new(Schema + "ProjectItem", new XAttribute("ReplaceParameters", "true"), new XAttribute("TargetFileName", file.Target), file.Source);

    private static XElement Data(Template template, int nameId, string package, params XElement[] others) =>
        new(Schema + "TemplateData",
            Text(Schema + "Name", package, nameId),
            Text(Schema + "Description", package, nameId + 1),
            new XElement(Schema + "Icon", Icon),
            new XElement(Schema + "ProjectType", "PGDT"),
            new XElement(Schema + "SortOrder", nameId),
            new XElement(Schema + "TemplateID", $"PGDT.Templates.{template.Id}"),
            new XElement(Schema + "DefaultName", template.Kind == Template.ProjectKind ? template.DefaultName : template.DefaultName + Extension(template.Files.Keys.First())),
            others);

    private static XElement Text(XName name, string package, int id) => new(name, new XAttribute("Package", package), new XAttribute("ID", id));

    // ".refactorlog.json" is one extension.
    private static string Extension(string file) => Path.GetFileName(file) is var name && name.IndexOf('.', StringComparison.Ordinal) is var dot and >= 0 ? name[dot..] : "";

    /// <summary>
    /// Parameters take their default value, because the dialogs of Visual Studio only ask for a name. The name itself is a
    /// parameter of Visual Studio, and the wizard gives it as an identifier.
    /// </summary>
    private static string Replace(Template template, string text, string sdkVersion) => Placeholder().Replace(text, match =>
    {
        var identifier = match.Groups[2].Success;
        return match.Groups[1].Value switch
        {
            "name" when template.Kind == Template.ProjectKind => "$projectname$",
            "name" => identifier ? "$pgdtidentifier$" : "$pgdtname$",
            "sdkVersion" => sdkVersion,
            var name => template.Parameters.Single(parameter => parameter.Name == name).Default is var value && identifier ? SqlIdentifier.Quote(value) : value,
        };
    });

    private static void AddTexts(string source, string target, IEnumerable<(int Id, string? Text)> texts)
    {
        var document = File.Exists(source) ? XDocument.Load(source) : new XDocument(new XElement("root"));
        document.Root!.Add(texts.Where(text => text.Text is not null).Select(text => new XElement("data",
            new XAttribute("name", text.Id.ToString(CultureInfo.InvariantCulture)), new XAttribute(XNamespace.Xml + "space", "preserve"), new XElement("value", text.Text))));
        Save(document.Root, target);
    }

    private static void Save(XElement element, string path) => WriteFile(path, element.ToString().ReplaceLineEndings("\n") + "\n");

    private static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [GeneratedRegex(@"\{\{(\w+)(:identifier)?\}\}")]
    private static partial Regex Placeholder();
}
