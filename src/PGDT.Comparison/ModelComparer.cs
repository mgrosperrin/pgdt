using System.Collections.Immutable;
using System.IO.Enumeration;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;

namespace PGDT.Comparison;

/// <summary>Compares two Models: what the Source wants, and what the Target has.</summary>
public static class ModelComparer
{
    /// <summary>What compares SQL and the names of types.</summary>
    public static PropertyNormalizers Normalizers { get; } = new(new ExpressionNormalizer(), new TypeNameNormalizer());

    /// <summary>Compares two Models.</summary>
    /// <param name="kinds">The element kinds of both.</param>
    /// <param name="source">The wanted structure.</param>
    /// <param name="target">The current structure.</param>
    /// <param name="options">See <see cref="ComparisonOptions"/>.</param>
    /// <param name="renames">What has another name, from the id in the Target to the id in the Source.</param>
    /// <param name="isSourceDatabase">Whether the Source has everything that a database has, and not only what a project says.</param>
    /// <param name="isTargetDatabase">The same for the Target.</param>
    public static ModelComparison Compare(
        ElementKindRegistry kinds, Model source, Model target, OptionSet? options = null, IEnumerable<KeyValuePair<ElementId, ElementId>>? renames = null,
        bool isSourceDatabase = false, bool isTargetDatabase = false)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        var context = new ComparisonContext(source, target, options, renames, KindServices.None.With(Normalizers)) { IsTargetProject = isSourceDatabase && !isTargetDatabase };
        var filter = new Filter(kinds, context.Options);
        var comparer = new ElementComparer(kinds, context);
        var report = new Report(kinds, context);
        var targets = target.Elements.ToDictionary(element => context.ToSource(element.Id));
        var existing = targets.Keys.ToHashSet();
        var provided = ImmutableArray.CreateBuilder<ProvidedElement>();
        foreach (var element in source.Elements)
        {
            var hasMatch = targets.Remove(element.Id, out var match);
            if (!filter.Includes(element.Id))
            {
                continue;
            }

            if (element.Provider is { } provider)
            {
                provided.Add(Describe(element, provider.Name, match));
            }
            else if (match?.Provider is { } other)
            {
                // The Package of the Target only refers to it, so it is not for this Package to change it.
                provided.Add(Describe(element, other.Name, match));
            }
            else if (!hasMatch && kinds.Get(element.Id.Kind).IsAsCreated(element)
                && (IsBrought(element) || (context.IsTargetProject && kinds.Get(element.Id.Kind).IsInNewDatabase(element.Id))))
            {
                // The Difference about what brings it says enough, and a project does not have to say what every database has.
            }
            else
            {
                report.Add(comparer.Compare(element, match));
            }
        }

        foreach (var (id, element) in targets)
        {
            if (!filter.Includes(id))
            {
                continue;
            }

            if (element.Provider is { } provider)
            {
                provided.Add(new(element, provider.Name, null, null, ComparisonMessages.ProvidedMissingFromSource(kinds.Get(id.Kind).DisplayName, id, provider.Name)) { IsMissingFromSource = true });
            }
            else if (isSourceDatabase || !kinds.Get(id.Kind).IsInNewDatabase(id))
            {
                report.Add(comparer.Compare(null, element));
            }
        }

        return new([.. report.Differences.OrderBy(item => item.Difference.Id)], provided.ToImmutable(), [.. report.Unverifiable.OrderBy(item => item.Element)], context);

        ProvidedElement Describe(Element element, string package, Element? match)
        {
            var difference = match is null ? null : Report.Verified(comparer.Compare(element, match), []);
            var kind = kinds.Get(element.Id.Kind).DisplayName;
            return new(element, package, match, difference, match is null ? ComparisonMessages.ProvidedMissing(kind, element.Id, package)
                : difference is null ? ComparisonMessages.ProvidedPresent(kind, element.Id, package)
                : ComparisonMessages.ProvidedDifferent(kind, element.Id, package));
        }

        // An element that another one implies comes with it.
        bool IsBrought(Element element)
        {
            for (var current = element; current?.ImpliedBy is { } origin; current = source.Find(origin))
            {
                if (!existing.Contains(origin) && filter.Includes(origin))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>What the options leave out.</summary>
    private sealed class Filter(ElementKindRegistry kinds, OptionSet options)
    {
        private readonly ImmutableArray<string> _included = options.Get(ComparisonOptions.IncludeSchemas);
        private readonly ImmutableArray<string> _excluded = options.Get(ComparisonOptions.ExcludeSchemas);
        private readonly ImmutableArray<string> _excludedKinds = options.Get(ComparisonOptions.ExcludeObjectTypes);
        private readonly ImmutableArray<string> _excludedNames = options.Get(ComparisonOptions.ExcludeObjects);

        public bool Includes(ElementId id) =>
            !_excludedKinds.Contains(id.Kind, StringComparer.OrdinalIgnoreCase)
            && (kinds.Get(id.Kind).SchemaOf(id) is not { } schema || ((_included.IsEmpty || _included.Contains(schema)) && !_excluded.Contains(schema)))
            && !_excludedNames.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, id.ToDisplay(), ignoreCase: false)
                || FileSystemName.MatchesSimpleExpression(pattern, WithoutQuotes(id), ignoreCase: false));

        // Nobody writes the quotes of uuid-ossp.
        private static string WithoutQuotes(ElementId id) => string.Join('.', id.Name.Parts) + (id.Signature is null ? "" : $"({id.Signature})");
    }

    private sealed class Report(ElementKindRegistry kinds, ComparisonContext context)
    {
        private readonly DifferenceId _ids = new(kinds, Normalizers);

        public List<ReportedDifference> Differences { get; } = [];

        public List<UnverifiableProperty> Unverifiable { get; } = [];

        public void Add(Difference? difference)
        {
            if (Verified(difference, Unverifiable) is { } verified)
            {
                Differences.Add(Describe(verified));
            }
        }

        /// <summary>A Difference without what may be the same.</summary>
        public static Difference? Verified(Difference? difference, List<UnverifiableProperty> unverifiable)
        {
            if (difference is null || difference.Kind != DifferenceKind.Alter)
            {
                return difference;
            }

            unverifiable.AddRange(difference.Properties.Where(property => property.IsUnverifiable).Select(property => new UnverifiableProperty(difference.Id, property)));
            var result = difference with
            {
                Properties = difference.Properties.RemoveAll(property => property.IsUnverifiable),
                Children = [.. difference.Children.Select(child => Verified(child, unverifiable)).OfType<Difference>()],
            };
            return result.Properties.IsEmpty && result.Children.IsEmpty && !result.IsRenamed ? null : result;
        }

        private ReportedDifference Describe(Difference difference)
        {
            var kind = kinds.Get(difference.Id.Kind).DisplayName;
            Message description = difference switch
            {
                { Kind: DifferenceKind.Create } => ComparisonMessages.DifferenceCreate(kind, difference.Id),
                { Kind: DifferenceKind.Drop } => ComparisonMessages.DifferenceDrop(kind, difference.Target!.Id),
                { RenamedFrom: { } previous } => ComparisonMessages.DifferenceRename(kind, previous, difference.Id),
                _ => ComparisonMessages.DifferenceAlter(kind, difference.Id),
            };
            return new(
                _ids.Of(difference),
                difference,
                description,
                [.. kinds.PartsOf(difference.Id.Kind).OfType<IRiskAssessor>().SelectMany(part => part.AssessRisks(difference, context))],
                [.. difference.Children.Select(Describe)]);
        }
    }
}
