using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;

namespace PGDT.Core.Options;

/// <summary>What an option applies to.</summary>
public enum OptionScope
{
    /// <summary>The comparison: which differences are looked for.</summary>
    Comparison,

    /// <summary>The deployment: what the script does about them.</summary>
    Deployment,
}

/// <summary>
/// Describes an option of a Publish profile. Declare each one once, as a <c>public static readonly</c> field:
/// <see cref="OptionRegistry"/> finds it, so an element kind adds options without editing a shared list.
/// </summary>
public abstract class OptionDefinition
{
    private protected OptionDefinition(string name, OptionScope scope, Message description)
    {
        ArgumentNullException.ThrowIfNull(description);
        if (string.IsNullOrEmpty(name) || !char.IsAsciiLetterLower(name[0]) || !name.All(char.IsAsciiLetterOrDigit))
        {
            throw new ArgumentException($"An option name is in camelCase: {name}", nameof(name));
        }

        Name = name;
        Scope = scope;
        Description = description;
    }

    /// <summary>The name in a Publish profile, in camelCase. On the command line it is <see cref="FlagName"/>.</summary>
    public string Name { get; }

    /// <summary>The name on the command line: <c>dropObjectsNotInSource</c> gives <c>--drop-objects-not-in-source</c>.</summary>
    public string FlagName => "--" + string.Concat(Name.Select(character =>
        char.IsAsciiLetterUpper(character) ? $"-{char.ToLowerInvariant(character)}" : character.ToString()));

    /// <summary>What the option applies to.</summary>
    public OptionScope Scope { get; }

    /// <summary>What the option does.</summary>
    public Message Description { get; }

    /// <summary>The values that it can have, as users write them; none when there is no list.</summary>
    public ImmutableArray<string> Choices { get; private set; } = [];

    /// <summary>The properties that are not compared when the option is true.</summary>
    internal ImmutableArray<ElementProperty> IgnoredProperties { get; private set; } = [];

    /// <summary>Reads a value, as written in a profile or on the command line.</summary>
    internal abstract bool TryParse(string text, [NotNullWhen(true)] out object? value);

    /// <summary>Reads a value from a Publish profile, where a list is an array and a number is not a text.</summary>
    internal abstract bool TryRead(JsonElement json, [NotNullWhen(true)] out object? value);

    /// <summary>An option that is true or false.</summary>
    public static OptionDefinition<bool> Flag(string name, OptionScope scope, Message description, bool defaultValue = false) =>
        new(name, scope, description, defaultValue, text => bool.TryParse(text, out var value) ? value : null);

    /// <summary>An option that makes the comparison skip some properties.</summary>
    public static OptionDefinition<bool> Ignore(string name, Message description, params ImmutableArray<ElementProperty> properties)
    {
        var option = Flag(name, OptionScope.Comparison, description);
        option.IgnoredProperties = properties;
        return option;
    }

    /// <summary>An option that is a whole number, zero or more.</summary>
    public static OptionDefinition<int> Number(string name, OptionScope scope, Message description, int defaultValue) =>
        new(name, scope, description, defaultValue, text =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null);

    /// <summary>An option with a few possible values, written in camelCase.</summary>
    public static OptionDefinition<T> Choice<T>(string name, OptionScope scope, Message description, T defaultValue)
        where T : struct, Enum
    {
        var option = new OptionDefinition<T>(name, scope, description, defaultValue, text =>
            Enum.GetNames<T>().FirstOrDefault(value => value.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } match
                ? Enum.Parse<T>(match)
                : null);
        option.Choices = [.. Enum.GetNames<T>().Select(JsonNamingPolicy.CamelCase.ConvertName)];
        return option;
    }

    /// <summary>An option that is a list of texts, separated by commas on the command line.</summary>
    public static OptionDefinition<ImmutableArray<string>> TextList(string name, OptionScope scope, Message description) =>
        new(name, scope, description, [], text =>
            ImmutableArray.Create(text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));
}

/// <summary>Describes an option and reads its values.</summary>
public sealed class OptionDefinition<T> : OptionDefinition
{
    private readonly Func<string, object?> _parse;

    internal OptionDefinition(string name, OptionScope scope, Message description, T defaultValue, Func<string, object?> parse)
        : base(name, scope, description)
    {
        DefaultValue = defaultValue;
        _parse = parse;
    }

    /// <summary>The value when nobody sets one.</summary>
    public T DefaultValue { get; }

    internal override bool TryRead(JsonElement json, [NotNullWhen(true)] out object? value)
    {
        value = json.ValueKind switch
        {
            JsonValueKind.Array when typeof(T) == typeof(ImmutableArray<string>) && json.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String) =>
                json.EnumerateArray().Select(item => item.GetString()!).ToImmutableArray(),
            JsonValueKind.True or JsonValueKind.False when typeof(T) == typeof(bool) => json.GetBoolean(),
            JsonValueKind.Number when typeof(T) == typeof(int) => _parse(json.GetRawText()),
            JsonValueKind.String when typeof(T).IsEnum => _parse(json.GetString()!),
            _ => null,
        };
        return value is not null;
    }

    internal override bool TryParse(string text, [NotNullWhen(true)] out object? value) => (value = _parse(text)) is not null;
}
