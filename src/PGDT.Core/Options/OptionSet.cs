using System.Collections.Immutable;
using System.Text.Json;
using PGDT.Core.Modeling;

namespace PGDT.Core.Options;

/// <summary>The values of some options; the others have their default value. Immutable.</summary>
public sealed class OptionSet
{
    private readonly ImmutableDictionary<OptionDefinition, object> _values;

    private OptionSet(ImmutableDictionary<OptionDefinition, object> values) => _values = values;

    /// <summary>Every option has its default value.</summary>
    public static OptionSet Default { get; } = new(ImmutableDictionary<OptionDefinition, object>.Empty);

    /// <summary>The value of an option.</summary>
    public T Get<T>(OptionDefinition<T> option)
    {
        ArgumentNullException.ThrowIfNull(option);
        return _values.TryGetValue(option, out var value) ? (T)value : option.DefaultValue;
    }

    /// <summary>The properties that the options say not to compare.</summary>
    internal IEnumerable<ElementProperty> IgnoredProperties =>
        _values.Where(item => item.Value is true).SelectMany(item => item.Key.IgnoredProperties);

    /// <summary>The same options, with one changed.</summary>
    public OptionSet With<T>(OptionDefinition<T> option, T value)
        where T : notnull => new(_values.SetItem(option, value));

    /// <summary>The same options, with one changed to a value written as text.</summary>
    /// <returns><see langword="null"/> when the text is not a value of the option.</returns>
    public OptionSet? WithText(OptionDefinition option, string text)
    {
        ArgumentNullException.ThrowIfNull(option);
        ArgumentNullException.ThrowIfNull(text);
        return option.TryParse(text, out var value) ? new(_values.SetItem(option, value)) : null;
    }

    /// <summary>The same options, with one changed to a value of a Publish profile.</summary>
    /// <returns><see langword="null"/> when the option cannot have this value.</returns>
    public OptionSet? WithJson(OptionDefinition option, JsonElement json)
    {
        ArgumentNullException.ThrowIfNull(option);
        return option.TryRead(json, out var value) ? new(_values.SetItem(option, value)) : null;
    }
}
