using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PGDT.VisualStudio.Database;

/// <summary>Where an option has an effect.</summary>
internal enum OptionScope
{
    /// <summary>On the list of Differences.</summary>
    Compare,

    /// <summary>On their deployment.</summary>
    Deploy,

    /// <summary>On the deployment of a whole project. A comparison has its own way to say it.</summary>
    Publish,
}

/// <summary>
/// An option of pgdt that a person can change. The name is the one of a publish profile. The default value is what pgdt
/// does when nobody says anything, and it is not written. The choices are the values, when there are only some.
/// </summary>
internal sealed record DatabaseOption(string Name, OptionScope Scope, string Default = "", params string[] Choices)
{
    public static IReadOnlyList<DatabaseOption> All { get; } =
    [
        new("includeSchemas", OptionScope.Compare),
        new("excludeSchemas", OptionScope.Compare),
        new("excludeObjects", OptionScope.Compare),
        new("excludeObjectTypes", OptionScope.Compare),
        new("ignoreOwner", OptionScope.Compare, "false"),
        new("ignorePrivileges", OptionScope.Compare, "false"),
        new("ignoreComments", OptionScope.Compare, "false"),
        new("dropPrivilegesNotInSource", OptionScope.Compare, "false"),
        new("dropObjectsNotInSource", OptionScope.Publish, "false"),
        new("transactionMode", OptionScope.Deploy, "single", "single", "perBatch", "none"),
        new("onUnverifiable", OptionScope.Deploy, "warn", "warn", "ignore", "fail"),
        new("lockTimeout", OptionScope.Deploy, "0"),
        new("statementTimeout", OptionScope.Deploy, "0"),
        new("commandTimeout", OptionScope.Deploy, "0"),
        new("createIndexesConcurrently", OptionScope.Deploy, "false"),
        new("populateMaterializedViews", OptionScope.Deploy, "true"),
        new("replaceEnums", OptionScope.Deploy, "false"),
    ];

    public bool IsBoolean => Default is "true" or "false";

    public bool IsNumber => Default == "0";

    public bool IsList => Default == "";

    public string Label => Texts.Get("Option_" + Name);

    /// <summary>The text of a value of <see cref="Choices"/>.</summary>
    public string LabelOf(string choice) => Texts.Get($"Option_{Name}_{choice}");

    /// <summary>Whether a text can be the value.</summary>
    public bool Accepts(string value) => Read(value) is not null;

    /// <summary>The value that a text means, or nothing. pgdt takes a choice in upper and lower case.</summary>
    public string? Read(string value) => IsBoolean ? (value is "true" or "false" ? value : null)
        : IsNumber ? (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number.ToString(CultureInfo.InvariantCulture) : null)
        : Choices.Length == 0 ? value : Choices.FirstOrDefault(choice => choice.Equals(value, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The values of the options that are not the default ones.</summary>
internal sealed class OptionValues
{
    private readonly Dictionary<string, string> _values = [];

    // What the profile says and that cannot be. It stays there, so that pgdt refuses the profile and says why.
    private readonly HashSet<string> _wrong = [];

    public string this[DatabaseOption option]
    {
        get => _values.TryGetValue(option.Name, out var value) ? value : option.Default;
        set
        {
            _wrong.Remove(option.Name);
            if (value == option.Default)
            {
                _values.Remove(option.Name);
            }
            else
            {
                _values[option.Name] = value;
            }
        }
    }

    public void Clear()
    {
        _values.Clear();
        _wrong.Clear();
    }

    public OptionValues Copy()
    {
        var copy = new OptionValues();
        foreach (var option in DatabaseOption.All)
        {
            copy[option] = this[option];
        }

        return copy;
    }

    /// <summary>The options as arguments of pgdt.</summary>
    public IEnumerable<string> ToArguments(params OptionScope[] scopes) => Changed.Where(option => scopes.Contains(option.Scope))
        .Select(option => $"--{string.Concat(option.Name.Select(letter => char.IsUpper(letter) ? "-" + char.ToLowerInvariant(letter) : letter.ToString()))}={this[option]}");

    /// <summary>Writes the options in a publish profile. What it had besides stays.</summary>
    public void WriteProfile(JsonObject profile)
    {
        foreach (var option in DatabaseOption.All.Where(option => !_wrong.Contains(option.Name)))
        {
            var value = this[option];
            profile.Remove(option.Name);
            if (value != option.Default)
            {
                profile[option.Name] = option.IsBoolean ? value == "true" : option.IsNumber ? int.Parse(value, CultureInfo.InvariantCulture)
                    : option.IsList ? new JsonArray([.. value.Split(',').Select(item => item.Trim()).Where(item => item != "").Select(item => (JsonNode?)item)]) : value;
            }
        }
    }

    /// <summary>Reads the options of a publish profile.</summary>
    public void ReadProfile(JsonObject profile)
    {
        Clear();
        foreach (var option in DatabaseOption.All)
        {
            if (!profile.TryGetPropertyValue(option.Name, out var value))
            {
                continue;
            }

            var text = value switch
            {
                JsonArray list when option.IsList && list.All(item => item?.GetValueKind() == JsonValueKind.String) => string.Join(",", list.Select(item => item!.ToString())),
                JsonValue one => TextOf(one),
                _ => null,
            };
            if (text is not null && option.Read(text) is { } known)
            {
                this[option] = known;
            }
            else
            {
                _wrong.Add(option.Name);
            }
        }
    }

    /// <summary>The options for a comparison that is saved, as VS Code writes them: texts, true and false.</summary>
    public JsonObject ToSession() => new(Changed.Select(option => new KeyValuePair<string, JsonNode?>(option.Name, option.IsBoolean ? (JsonNode)(this[option] == "true") : this[option])));

    /// <summary>Reads the options that a comparison had. Anyone could have written the file.</summary>
    public void ReadSession(JsonObject options)
    {
        Clear();
        foreach (var option in DatabaseOption.All)
        {
            if (options[option.Name] is JsonValue value && option.Read(TextOf(value)) is { } known)
            {
                this[option] = known;
            }
        }
    }

    private IEnumerable<DatabaseOption> Changed => DatabaseOption.All.Where(option => _values.ContainsKey(option.Name));

    private static string TextOf(JsonNode value) => value.GetValueKind() switch
    {
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => value.ToString(),
    };
}
