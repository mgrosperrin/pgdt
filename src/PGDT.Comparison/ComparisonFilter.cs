using System.Collections.Immutable;
using System.IO.Enumeration;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Options;

namespace PGDT.Comparison;

/// <summary>What the options leave out of a comparison.</summary>
public sealed class ComparisonFilter
{
    private readonly ElementKindRegistry _kinds;
    private readonly ImmutableArray<string> _included;
    private readonly ImmutableArray<string> _excluded;
    private readonly ImmutableArray<string> _excludedKinds;
    private readonly ImmutableArray<string> _excludedNames;

    /// <summary>Creates a filter from <see cref="ComparisonOptions"/>.</summary>
    public ComparisonFilter(ElementKindRegistry kinds, OptionSet options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _kinds = kinds;
        _included = options.Get(ComparisonOptions.IncludeSchemas);
        _excluded = options.Get(ComparisonOptions.ExcludeSchemas);
        _excludedKinds = options.Get(ComparisonOptions.ExcludeObjectTypes);
        _excludedNames = options.Get(ComparisonOptions.ExcludeObjects);
    }

    /// <summary>Whether a top-level element is compared.</summary>
    public bool Includes(ElementId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return !_excludedKinds.Contains(id.Kind, StringComparer.OrdinalIgnoreCase)
            && (_kinds.Get(id.Kind).SchemaOf(id) is not { } schema || ((_included.IsEmpty || _included.Contains(schema)) && !_excluded.Contains(schema)))
            && !_excludedNames.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, id.ToDisplay(), ignoreCase: false)
                || FileSystemName.MatchesSimpleExpression(pattern, WithoutQuotes(id), ignoreCase: false));
    }

    /// <summary>
    /// Whether an element that only the Target has is compared. When someone names the schemas to compare, an extension of
    /// another project is not something to drop: it is in no schema.
    /// </summary>
    public bool IncludesUnknown(ElementId id) => Includes(id) && (_included.IsEmpty || _kinds.Get(id.Kind).SchemaOf(id) is not null);

    // Nobody writes the quotes of uuid-ossp.
    private static string WithoutQuotes(ElementId id) => string.Join('.', id.Name.Parts) + (id.Signature is null ? "" : $"({id.Signature})");
}
