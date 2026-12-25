using Google.Protobuf;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Types;

namespace PGDT.Elements.Queries;

/// <summary>Says whether two queries are the same. The names of their columns do not count.</summary>
internal static class QueryComparison
{
    /// <summary>Compares two queries, which it changes.</summary>
    /// <param name="wanted">The query of the Source.</param>
    /// <param name="source">What it reads.</param>
    /// <param name="current">The query of the Target.</param>
    /// <param name="target">What that one reads.</param>
    /// <param name="parameters">For statements in the body of a function, what each version gives to them.</param>
    public static ComparisonResult Compare(IMessage wanted, Model source, IMessage current, Model target, (QueryParameters Source, QueryParameters Target)? parameters = null)
    {
        var left = QueryCanonicalizer.Canonicalize(wanted, source, parameters?.Source);
        var right = QueryCanonicalizer.Canonicalize(current, target, parameters?.Target);
        var result = ExpressionNormalizer.CompareQueries(left.Query, TypeNames.WithDomains(new(left.Types), source), right.Query, TypeNames.WithDomains(new(right.Types), target));

        // What is not understood can look different and be the same.
        return result == ComparisonResult.Different && !(left.IsCertain && right.IsCertain) ? ComparisonResult.Unverifiable : result;
    }
}
