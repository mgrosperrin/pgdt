using System.Collections.Immutable;
using System.Reflection;

namespace PGDT.Core.Options;

/// <summary>Every option of some assemblies, found by scanning them.</summary>
public sealed class OptionRegistry
{
    /// <summary>Finds the <c>static readonly</c> fields that hold an <see cref="OptionDefinition"/>.</summary>
    /// <exception cref="InvalidOperationException">Two options have the same name.</exception>
    public OptionRegistry(IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        var options = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.ContainsGenericParameters)
            .SelectMany(type => type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(field => typeof(OptionDefinition).IsAssignableFrom(field.FieldType))
            .Select(field => (OptionDefinition)field.GetValue(null)!)
            .ToArray();
        var duplicate = options.GroupBy(option => option.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
        Options = duplicate is null
            ? options.ToImmutableSortedDictionary(option => option.Name, option => option, StringComparer.OrdinalIgnoreCase)
            : throw new InvalidOperationException($"Two options have the name {duplicate.Key}.");
    }

    /// <summary>The options by name.</summary>
    public ImmutableSortedDictionary<string, OptionDefinition> Options { get; }
}
