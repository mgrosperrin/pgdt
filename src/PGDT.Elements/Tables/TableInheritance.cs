using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Elements.Indexes;
using PGDT.Elements.Types;

namespace PGDT.Elements.Tables;

/// <summary>
/// What a table gets from others: the partitioned table that it is a partition of, or the tables of <c>INHERITS</c>. It
/// has their columns, but not their constraints nor their indexes: PostgreSQL makes these by itself (ADR 0018).
/// </summary>
internal static class TableInheritance
{
    // The same questions come back for each column of each partition.
    private static readonly ConditionalWeakTable<ComparisonContext, ConcurrentDictionary<ElementId, bool>> Replaced = [], Moved = [];

    /// <summary>The tables that a table gets columns from, in order.</summary>
    public static ImmutableArray<ElementId> ParentsOf(Element table) => table.Get(TableKind.PartitionOf) is { } parent ? [parent] : table.Get(TableKind.Parents);

    /// <summary>All the tables that a table gets something from, the nearest first.</summary>
    /// <param name="table">The table.</param>
    /// <param name="find">Finds an element.</param>
    public static IEnumerable<Element> AncestorsOf(Element table, Func<ElementId, Element?> find)
    {
        var seen = new HashSet<ElementId> { table.Id };
        var next = new Queue<ElementId>(ParentsOf(table));
        while (next.TryDequeue(out var id))
        {
            if (seen.Add(id) && find(id) is { } found)
            {
                yield return found;
                foreach (var parent in ParentsOf(found))
                {
                    next.Enqueue(parent);
                }
            }
        }
    }

    /// <summary>The checks that a table gets, and that no script of its own says.</summary>
    public static IEnumerable<Element> ChecksOf(Element table, Func<ElementId, Element?> find) => AncestorsOf(table, find).SelectMany(ancestor => ancestor.Children)
        .Where(child => child.Get(ConstraintKind.Type) == ConstraintKind.Check && !child.Get(ConstraintKind.IsNoInherit)).DistinctBy(check => check.Id.Name.Name);

    /// <summary>The keys and the indexes that a partition gets.</summary>
    public static IEnumerable<Element> IndexesOf(Element table, Func<ElementId, Element?> find) => table.Get(TableKind.PartitionOf) is null ? []
        : AncestorsOf(table, find).SelectMany(ancestor => ancestor.Children).Where(child => child.Id.Kind == IndexKind.KindId || ConstraintKind.HasIndex(child.Get(ConstraintKind.Type)));

    /// <summary>The name of the same column in another table.</summary>
    public static ImmutableArray<ElementId> Translate(ImmutableArray<ElementId> columns, ElementId table) => ConstraintKind.ColumnsOf(table.Name, columns.Select(column => column.Name.Name));

    /// <summary>
    /// Whether a table stays under another one during the whole deployment. What happens to the columns of that one then
    /// also happens to its own.
    /// </summary>
    public static bool StaysUnder(ElementId table, ElementId parent, ComparisonContext context) =>
        context.Source.Find(table) is { } source && context.Target.Find(table) is { } target
        && ParentsOf(source).Contains(parent) && ParentsOf(target).Contains(parent) && !IsReplaced(parent, context) && !IsMoved(source, target, context);

    /// <summary>Whether both sides have a column that comes from the same one, which stays.</summary>
    public static bool IsCopied(Element source, Element target, ComparisonContext context) =>
        source.ImpliedBy is { } origin && origin.Equals(target.ImpliedBy) && StaysUnder(TableKind.IdOf(source.Id.Name.Qualifier!), TableKind.IdOf(origin.Name.Qualifier!), context);

    /// <summary>Whether a column has the value that it got on both sides: what changes the other column changes it too.</summary>
    public static bool Follows(Element source, Element target, ElementProperty property, ComparisonContext context) =>
        IsCopied(source, target, context) && context.Source.Find(source.ImpliedBy!) is { } wanted && context.Target.Find(target.ImpliedBy!) is { } current
        && Equals(source.ValueOf(property), wanted.ValueOf(property)) && Equals(target.ValueOf(property), current.ValueOf(property));

    /// <summary>Whether a table goes and comes back, because PostgreSQL cannot change how it is partitioned.</summary>
    public static bool IsReplaced(ElementId table, ComparisonContext context) => Replaced.GetOrCreateValue(context).GetOrAdd(table, id =>
        context.Source.Find(id) is { } source && context.Target.Find(id) is { } target && IsReplaced(source, target, context));

    /// <summary>Whether a partition has to leave its table for a while: it has other bounds, or its table is replaced.</summary>
    public static bool IsMoved(Element source, Element target, ComparisonContext context) => source.Get(TableKind.PartitionOf) is not null && target.Get(TableKind.PartitionOf) is not null
        && Moved.GetOrCreateValue(context).GetOrAdd(source.Id, _ =>
            !source.Get(TableKind.PartitionOf)!.Equals(target.Get(TableKind.PartitionOf)) || IsReplaced(source.Get(TableKind.PartitionOf)!, context) || CompareBounds(source, target, context) == ComparisonResult.Different);

    /// <summary>Compares the bounds of two partitions.</summary>
    public static ComparisonResult CompareBounds(Element source, Element target, ComparisonContext context)
    {
        var (wanted, current) = (source.Get(TableKind.Bound), target.Get(TableKind.Bound));
        return wanted == current ? ComparisonResult.Equal
            : PartitionBound.Parse(wanted) is { } first && PartitionBound.Parse(current) is { } second
                ? first.Compare(second, source.Get(TableKind.PartitionOf) is { } parent && context.Source.Find(parent) is { } table ? Comparable(KeyTypesOf(table, context.Source), context.Source) : [])
                : ComparisonResult.Different;
    }

    /// <summary>The types of the keys of a partitioned table; <see langword="null"/> when it is not certain.</summary>
    public static ImmutableArray<string?> KeyTypesOf(Element table, Model model) => [.. IndexKey.Read(table.Get(TableKind.PartitionKeys)).Select(key =>
        key.Column is { } column && model.Find(column)?.Get(ColumnKind.Type) is { } type ? TypeNameNormalizer.Normalize(TypeNames.BaseOf(type, model))
        : key.Expression is { } expression ? ExpressionNormalizer.TypeOf(expression, TypeNames.WithDomains(ColumnKind.TypesOf(table.Children), model)) : null)];

    /// <summary>The same types, for <see cref="PartitionBound"/>, which does not know the project.</summary>
    public static ImmutableArray<string?> Comparable(ImmutableArray<string?> types, Model model) => [.. types.Select(type => type is not null && TypeNames.IsEnum(type, model) ? PartitionBound.Enumeration : type)];

    /// <summary>The columns that the key of a partitioned table uses.</summary>
    public static ImmutableArray<ElementId> KeyColumnsOf(Element table) => [.. IndexKey.Read(table.Get(TableKind.PartitionKeys))
        .SelectMany(key => key.Column is not null ? [key.Column] : SqlTree.Parse(key.Expression!)?.Columns().Select(column => ColumnKind.IdOf(table.Id.Name, column.Name)) ?? []).Distinct()];

    private static bool IsReplaced(Element source, Element target, ComparisonContext context)
    {
        var strategy = source.Get(TableKind.PartitionStrategy);
        if (strategy is null && target.Get(TableKind.PartitionStrategy) is null)
        {
            return false;
        }

        return strategy != target.Get(TableKind.PartitionStrategy)
            || IndexComparison.CompareKeys(IndexKey.Read(source.Get(TableKind.PartitionKeys)), IndexKey.Read(target.Get(TableKind.PartitionKeys)), source, target, context) == ComparisonResult.Different
            || KeyColumnsOf(source).Any(column => context.Source.Find(column) is { } wanted && context.Target.Find(column) is { } current
                && (TypeNameNormalizer.Normalize(wanted.Get(ColumnKind.Type)!) != TypeNameNormalizer.Normalize(current.Get(ColumnKind.Type)!) || wanted.Get(ColumnKind.Collation) != current.Get(ColumnKind.Collation)));
    }
}
