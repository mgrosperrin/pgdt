using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Types;
using PgSqlParser;

namespace PGDT.Elements.Queries;

/// <summary>Says whether two queries are the same. The names of their columns do not count.</summary>
internal static class QueryComparison
{
    /// <summary>Compares two queries, which it changes.</summary>
    /// <param name="wanted">The query of the Source.</param>
    /// <param name="source">What it reads.</param>
    /// <param name="current">The query of the Target.</param>
    /// <param name="target">What that one reads.</param>
    public static ComparisonResult Compare(SelectStmt wanted, Model source, SelectStmt current, Model target)
    {
        var left = QueryCanonicalizer.Canonicalize(wanted, source);
        var right = QueryCanonicalizer.Canonicalize(current, target);
        var result = ExpressionNormalizer.CompareQueries(left.Query, TypeNames.WithDomains(new(left.Types), source), right.Query, TypeNames.WithDomains(new(right.Types), target));

        // What is not understood can look different and be the same.
        return result == ComparisonResult.Different && !(left.IsCertain && right.IsCertain) ? ComparisonResult.Unverifiable : result;
    }
}
