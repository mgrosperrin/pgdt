using System.Collections.Immutable;
using PGDT.Core.Modeling;
using PGDT.Core.Options;

namespace PGDT.Comparison;

/// <summary>The options of every comparison. Element kinds add theirs where they are.</summary>
public static class ComparisonOptions
{
    /// <summary>Only these schemas; none means all.</summary>
    public static readonly OptionDefinition<ImmutableArray<string>> IncludeSchemas =
        OptionDefinition.TextList("includeSchemas", OptionScope.Comparison, ComparisonMessages.OptionIncludeSchemas());

    /// <summary>Not these schemas.</summary>
    public static readonly OptionDefinition<ImmutableArray<string>> ExcludeSchemas =
        OptionDefinition.TextList("excludeSchemas", OptionScope.Comparison, ComparisonMessages.OptionExcludeSchemas());

    /// <summary>Not these element kinds.</summary>
    public static readonly OptionDefinition<ImmutableArray<string>> ExcludeObjectTypes =
        OptionDefinition.TextList("excludeObjectTypes", OptionScope.Comparison, ComparisonMessages.OptionExcludeObjectTypes());

    /// <summary>Not the elements whose name matches one of these patterns.</summary>
    public static readonly OptionDefinition<ImmutableArray<string>> ExcludeObjects =
        OptionDefinition.TextList("excludeObjects", OptionScope.Comparison, ComparisonMessages.OptionExcludeObjects());

    /// <summary>Not the comments.</summary>
    public static readonly OptionDefinition<bool> IgnoreComments =
        OptionDefinition.Ignore("ignoreComments", ComparisonMessages.OptionIgnoreComments(), ElementProperty.Comment);
}
