using System.Globalization;
using System.Text;
using Microsoft.Build.Framework;

namespace PGDT.Build;

/// <summary>
/// Writes the build manifest, which tells the compiler what the project has. The file only changes when the project
/// does: this is how a build knows that a script was added or removed.
/// </summary>
public sealed class WriteBuildManifest : Microsoft.Build.Utilities.Task
{
    /// <summary>Creates the task.</summary>
    public WriteBuildManifest()
        : base(BuildStrings.Resources)
    {
    }

    /// <summary>The file to write.</summary>
    [Required]
    public string Path { get; set; } = "";

    /// <summary>The folder of the project.</summary>
    [Required]
    public string ProjectDirectory { get; set; } = "";

    /// <summary>The Package to make.</summary>
    [Required]
    public string Output { get; set; } = "";

    /// <summary>The name of the Package.</summary>
    [Required]
    public string PackageName { get; set; } = "";

    /// <summary>The version of the Package.</summary>
    [Required]
    public string PackageVersion { get; set; } = "";

    /// <summary>The PostgreSQL major version.</summary>
    [Required]
    public string PostgresVersion { get; set; } = "";

    /// <summary>The schemas where names are looked for, separated as in MSBuild or as in PostgreSQL.</summary>
    public string SearchPath { get; set; } = "";

    /// <summary>Whether to look for tables and columns in the bodies in PL/pgSQL.</summary>
    public bool CheckPlpgsqlBodies { get; set; } = true;

    /// <summary>Whether warnings are errors.</summary>
    public bool TreatWarningsAsErrors { get; set; }

    /// <summary>The codes of the warnings that are errors, separated by semicolons or commas.</summary>
    public string WarningsAsErrors { get; set; } = "";

    /// <summary>The codes of the warnings to hide, separated by semicolons or commas.</summary>
    public string NoWarn { get; set; } = "";

    /// <summary>The definition scripts.</summary>
    public ITaskItem[] Scripts { get; set; } = [];

    /// <summary>What to run before the deployment, in order.</summary>
    public ITaskItem[] PreDeploymentScripts { get; set; } = [];

    /// <summary>What to run after the deployment, in order.</summary>
    public ITaskItem[] PostDeploymentScripts { get; set; } = [];

    /// <summary>The files that say which names the elements had.</summary>
    public ITaskItem[] Refactorlogs { get; set; } = [];

    /// <summary>The extensions, by name, or with the metadata <c>Pack</c> when PGDT does not have their pack.</summary>
    public ITaskItem[] Extensions { get; set; } = [];

    /// <summary>The roles that the databases must have, by name.</summary>
    public ITaskItem[] Roles { get; set; } = [];

    /// <summary>The Packages, by path, with the metadata <c>Mode</c>.</summary>
    public ITaskItem[] Packages { get; set; } = [];

    /// <inheritdoc />
    public override bool Execute()
    {
        if (!int.TryParse(PostgresVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var postgresVersion))
        {
            LogWrongValue("PostgresVersion", PostgresVersion);
        }

        var json = new JsonText();
        json.Object(() =>
        {
            json.Member("schemaVersion").Number(1);
            json.Member("projectDirectory").Text(ProjectDirectory);
            json.Member("output").Text(Output);
            json.Member("name").Text(PackageName);
            json.Member("version").Text(PackageVersion);
            json.Member("properties").Object(() =>
            {
                json.Member("postgresVersion").Number(postgresVersion);
                json.Member("searchPath").Texts(Split(SearchPath));
                json.Member("checkPlpgsqlBodies").Flag(CheckPlpgsqlBodies);
                json.Member("treatWarningsAsErrors").Flag(TreatWarningsAsErrors);
                json.Member("warningsAsErrors").Texts(Split(WarningsAsErrors));
                json.Member("noWarn").Texts(Split(NoWarn));
            });
            json.Member("items").Array(() =>
            {
                WriteItems(json, "build", Scripts);
                WriteItems(json, "preDeploy", PreDeploymentScripts);
                WriteItems(json, "postDeploy", PostDeploymentScripts);
                WriteItems(json, "refactorlog", Refactorlogs);
            });
            json.Member("references").Array(() => WriteReferences(json));
        });

        if (Log.HasLoggedErrors)
        {
            return false;
        }

        var text = json.ToString();
        if (!File.Exists(Path) || File.ReadAllText(Path) != text)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
            File.WriteAllText(Path, text);
        }

        return true;
    }

    private static IEnumerable<string> Split(string values) => values.Split(';', ',').Select(value => value.Trim()).Where(value => value.Length > 0);

    private static void WriteItems(JsonText json, string kind, ITaskItem[] items)
    {
        foreach (var item in items)
        {
            json.Object(() =>
            {
                json.Member("kind").Text(kind);
                json.Member("path").Text(item.ItemSpec);
            });
        }
    }

    private void WriteReferences(JsonText json)
    {
        foreach (var extension in Extensions)
        {
            json.Object(() =>
            {
                json.Member("kind").Text("extension");
                json.Member("name").Text(extension.ItemSpec);
                WriteOptional(json, "path", extension.GetMetadata("Pack"));
                WriteOptional(json, "version", extension.GetMetadata("Version"));
            });
        }

        foreach (var role in Roles)
        {
            json.Object(() =>
            {
                json.Member("kind").Text("role");
                json.Member("name").Text(role.ItemSpec);
            });
        }

        foreach (var package in Packages)
        {
            var mode = package.GetMetadata("Mode");
            if (mode.Length > 0 && !mode.Equals("External", StringComparison.OrdinalIgnoreCase) && !mode.Equals("Merge", StringComparison.OrdinalIgnoreCase))
            {
                LogWrongValue("Mode", mode);
            }

            json.Object(() =>
            {
                json.Member("kind").Text("package");
                json.Member("path").Text(package.ItemSpec);
                json.Member("mode").Text(mode.Equals("Merge", StringComparison.OrdinalIgnoreCase) ? "merge" : "external");
                WriteOptional(json, "nuGetId", package.GetMetadata("NuGetPackageId"));
            });
        }
    }

    private static void WriteOptional(JsonText json, string name, string value)
    {
        if (value.Length > 0)
        {
            json.Member(name).Text(value);
        }
    }

    private void LogWrongValue(string name, string value) => Log.LogErrorWithCodeFromResources(BuildStrings.WrongValue, name, value);
}

/// <summary>
/// Writes JSON. A library would be one more assembly to load in MSBuild, where another version of it can already be.
/// </summary>
internal sealed class JsonText
{
    private readonly StringBuilder _text = new();
    private int _depth;
    private bool _isFirst = true;
    private bool _isMember;

    public JsonText Member(string name)
    {
        Start();
        Quote(name);
        _text.Append(": ");
        _isMember = true;
        return this;
    }

    public void Object(Action content) => Block('{', '}', content);

    public void Array(Action content) => Block('[', ']', content);

    public void Texts(IEnumerable<string> values) => Array(() =>
    {
        foreach (var value in values)
        {
            Text(value);
        }
    });

    public void Text(string value)
    {
        Start();
        Quote(value);
    }

    public void Number(int value)
    {
        Start();
        _text.Append(value.ToString(CultureInfo.InvariantCulture));
    }

    public void Flag(bool value)
    {
        Start();
        _text.Append(value ? "true" : "false");
    }

    public override string ToString() => _text + "\n";

    private void Block(char start, char end, Action content)
    {
        Start();
        _text.Append(start);
        _depth++;
        _isFirst = true;
        content();
        _depth--;
        if (!_isFirst)
        {
            NewLine();
        }

        _text.Append(end);
        _isFirst = false;
    }

    /// <summary>What separates a value from the one before.</summary>
    private void Start()
    {
        if (_isMember)
        {
            _isMember = false;
            return;
        }

        if (!_isFirst)
        {
            _text.Append(',');
        }

        if (_depth > 0)
        {
            NewLine();
        }

        _isFirst = false;
    }

    private void NewLine() => _text.Append('\n').Append(' ', _depth * 2);

    private void Quote(string value)
    {
        _text.Append('"');
        foreach (var character in value)
        {
            _ = character switch
            {
                '"' or '\\' => _text.Append('\\').Append(character),
                < ' ' or '\u2028' or '\u2029' => _text.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture)),
                _ => _text.Append(character),
            };
        }

        _text.Append('"');
    }
}
