using System.Collections.Immutable;
using System.Reflection;

namespace PGDT.Core.Diagnostics;

/// <summary>Every type of Diagnostic of some assemblies, found by scanning them.</summary>
public sealed class DiagnosticRegistry
{
    /// <summary>Finds the <c>static readonly</c> fields of type <see cref="DiagnosticDescriptor"/>.</summary>
    /// <exception cref="InvalidOperationException">Two descriptors have the same code.</exception>
    public DiagnosticRegistry(IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        var descriptors = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.ContainsGenericParameters)
            .SelectMany(type => type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(field => field.FieldType == typeof(DiagnosticDescriptor))
            .Select(field => (DiagnosticDescriptor)field.GetValue(null)!)
            .OrderBy(descriptor => descriptor.Code, StringComparer.Ordinal)
            .ToImmutableArray();
        var duplicate = descriptors.GroupBy(descriptor => descriptor.Code).FirstOrDefault(group => group.Count() > 1);
        Descriptors = duplicate is null
            ? descriptors
            : throw new InvalidOperationException($"Two Diagnostics have the code {duplicate.Key}.");
    }

    /// <summary>The descriptors, sorted by code.</summary>
    public ImmutableArray<DiagnosticDescriptor> Descriptors { get; }
}
