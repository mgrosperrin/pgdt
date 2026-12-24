using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Indexes;

/// <summary>Compares what can be written in several ways, for an index and for a constraint that has one.</summary>
internal static class IndexComparison
{
    private const string DefaultCollation = "pg_catalog.default", BinaryCollation = "pg_catalog.\"C\"";

    /// <summary>Compares a property of <see cref="IndexDefinition"/>.</summary>
    /// <returns><see langword="null"/> to compare the values as they are.</returns>
    public static ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        if (ReferenceEquals(definition, IndexDefinition.Tablespace))
        {
            // The server does not say the usual one, and a script can.
            return (source.Get(IndexDefinition.Tablespace), target.Get(IndexDefinition.Tablespace)) is (IndexDefinition.UsualTablespace, null) or (null, IndexDefinition.UsualTablespace)
                ? ComparisonResult.Equal
                : null;
        }

        if (ReferenceEquals(definition, IndexDefinition.Predicate))
        {
            return source.Get(IndexDefinition.Predicate) is { } wanted && target.Get(IndexDefinition.Predicate) is { } current
                ? ColumnKind.CompareExpressions(wanted, current, source, target, context)
                : null;
        }

        if (!ReferenceEquals(definition, IndexDefinition.Keys))
        {
            return null;
        }

        var (left, right) = (IndexDefinition.KeysOf(source), IndexDefinition.KeysOf(target));
        if (left.Length != right.Length)
        {
            return ComparisonResult.Different;
        }

        ComparisonResult[] results = [.. left.Zip(right, (wanted, current) => Compare(wanted, current, source, target, context))];
        return results.Contains(ComparisonResult.Different) ? ComparisonResult.Different
            : results.Contains(ComparisonResult.Unverifiable) ? ComparisonResult.Unverifiable
            : ComparisonResult.Equal;
    }

    private static ComparisonResult Compare(IndexKey source, IndexKey target, Element index, Element targetIndex, ComparisonContext context)
    {
        if (source.IsDescending != target.IsDescending || source.IsNullsFirst != target.IsNullsFirst || source.Operator != target.Operator
            || !source.Parameters.SequenceEqual(target.Parameters)
            || (source.Column is null) != (target.Column is null)
            || (source.Column is not null && !source.Column.Equals(context.ToSource(target.Column!))))
        {
            return ComparisonResult.Different;
        }

        var isUncertain = false;
        if (source.OperatorClass != target.OperatorClass)
        {
            // The server never writes the usual class. A script can, and for some types nobody knows here that it is the usual one.
            var (script, server) = context.IsTargetProject ? (target.OperatorClass, source.OperatorClass) : (source.OperatorClass, target.OperatorClass);
            if (script is null || server is not null || IsNeverUsual(script))
            {
                return ComparisonResult.Different;
            }

            isUncertain = true;
        }

        if (source.Collation != target.Collation)
        {
            // Only an expression can be written with the collation that it has anyway.
            var isUsual = source.Expression is null || (source.Collation is not null && target.Collation is not null)
                ? false
                : IsUsual(source.Collation ?? target.Collation!, source.Expression, index, context);
            if (isUsual == false)
            {
                return ComparisonResult.Different;
            }

            isUncertain |= isUsual is null;
        }

        var result = source.Expression is null ? ComparisonResult.Equal : ColumnKind.CompareExpressions(source.Expression, target.Expression!, index, targetIndex, context);
        return result == ComparisonResult.Equal && isUncertain ? ComparisonResult.Unverifiable : result;
    }

    /// <summary>Whether PostgreSQL only uses a class for an index that names it.</summary>
    private static bool IsNeverUsual(string operatorClass) =>
        CatalogPacks.PostgreSql(PostgresSqlParser.GrammarVersion).FindOperatorClasses(QualifiedName.Parse(operatorClass)) is { IsFound: true } found && found.Items.All(item => !item.IsDefault);

    /// <summary>Whether an expression has a collation without being told, because of its columns.</summary>
    /// <returns><see langword="null"/> when they do not agree.</returns>
    private static bool? IsUsual(string collation, string expression, Element index, ComparisonContext context)
    {
        if (SqlTree.Parse(expression) is not { } tree || expression.Contains("COLLATE", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var names = tree.Columns().Select(name => name.Name).ToHashSet(StringComparer.Ordinal);
        var found = (context.Source.ParentOf(index.Id)?.Children ?? [])
            .Where(child => child.Id.Kind == ColumnKind.KindId && names.Contains(child.Id.Name.Name))
            .Select(column => column.Get(ColumnKind.Collation) ?? (column.Get(ColumnKind.Type) == "name" ? BinaryCollation : IsText(column) ? DefaultCollation : null))
            .OfType<string>().Distinct(StringComparer.Ordinal).DefaultIfEmpty(DefaultCollation).ToList();
        return found.Count == 1 ? found[0] == collation : found.Contains(collation) ? null : false;
    }

    private static bool IsText(Element column) => SqlTree.ParseNode($"NULL::{column.Get(ColumnKind.Type)}") is TypeCast { TypeName: { } type }
        && type.Names[^1].String.Sval is "text" or "varchar" or "bpchar" or "citext";
}
