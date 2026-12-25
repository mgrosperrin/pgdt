using System.Collections.Immutable;
using PGDT.Comparison.Normalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Elements.Expressions;
using PGDT.Elements.Indexes;
using PGDT.Elements.Types;

namespace PGDT.Elements.Tables;

/// <summary>What PostgreSQL refuses about partitions and inheritance, once all tables are known.</summary>
internal sealed class TableValidator(Element table, ValidationContext context)
{
    /// <summary>Does the work.</summary>
    public void Validate()
    {
        if (table.Get(TableKind.PartitionStrategy) is { } strategy)
        {
            CheckKeys();
            CheckPartitions(strategy);
        }

        CheckColumns();
        CheckIndexes();
        CheckReferences();
    }

    /// <summary>PostgreSQL only looks for the same value in one partition.</summary>
    private void CheckKeys()
    {
        var keys = IndexKey.Read(table.Get(TableKind.PartitionKeys));
        var columns = keys.Select(key => key.Column).OfType<ElementId>().ToHashSet();
        foreach (var child in table.Children.Where(child => child.Get(IndexKind.IsUnique) || child.Get(ConstraintKind.Type) is ConstraintKind.PrimaryKey or ConstraintKind.Unique))
        {
            var used = child.Id.Kind == IndexKind.KindId ? IndexDefinition.KeysOf(child).Select(key => key.Column).OfType<ElementId>() : child.Get(ConstraintKind.Columns);
            if (columns.Count < keys.Length || !columns.IsSubsetOf(used))
            {
                Report(TableKind.KeyWithoutPartitionKey, child, TableMessages.PGDT2052(child.Id.Name.Name, table.Id, string.Join(", ", keys.Select(key => key.ToSql()))));
            }
        }

        if (TableInheritance.KeyColumnsOf(table).Any(column => context.Model.Find(column)?.Get(ColumnKind.Generated) is not null))
        {
            Report(TableKind.NotForPartitioned, table, TableMessages.PGDT1046(table.Id, $"PARTITION BY {TableKind.PartitionKeyToSql(table.Get(TableKind.PartitionStrategy)!, table)}"));
        }

        foreach (var check in table.Children.Where(child => child.Get(ConstraintKind.IsNoInherit)))
        {
            Report(TableKind.NotForPartitioned, check, TableMessages.PGDT1046(table.Id, "NO INHERIT"));
        }
    }

    private void CheckPartitions(string strategy)
    {
        var types = TableInheritance.KeyTypesOf(table, context.Model);
        var partitions = context.Model.OfKind(TableKind.KindId).Where(other => table.Id.Equals(other.Get(TableKind.PartitionOf)))
            .Select(partition => (Table: partition, Bound: PartitionBound.Parse(partition.Get(TableKind.Bound)))).Where(item => item.Bound is not null).ToList();
        var valid = new List<(Element Table, PartitionBound Bound)>();
        foreach (var (partition, bound) in partitions)
        {
            CheckLabels(partition, bound!, types);
            if (IsPossible(bound!, strategy, types))
            {
                valid.Add((partition, bound!));
            }
            else
            {
                Report(TableKind.WrongBound, partition, TableMessages.PGDT2050(bound!.ToString(), table.Id, TableKind.PartitionKeyToSql(strategy, table)));
            }
        }

        CheckOverlaps(strategy, valid, TableInheritance.Comparable(types, context.Model));
        if (strategy == PartitionBound.Hash)
        {
            // Each modulus divides the next one.
            valid = [.. valid.OrderBy(item => item.Bound.Division.Modulus)];
            foreach (var (first, second) in valid.Zip(valid.Skip(1)).Where(pair => pair.Second.Bound.Division.Modulus % pair.First.Bound.Division.Modulus != 0))
            {
                Report(TableKind.WrongBound, second.Table, TableMessages.PGDT2050(second.Bound.ToString(), table.Id, TableKind.PartitionKeyToSql(strategy, table)));
            }
        }
    }

    private void CheckLabels(Element partition, PartitionBound bound, ImmutableArray<string?> types)
    {
        foreach (var (index, type) in types.Index())
        {
            if (type is not null && TypeNames.NameOf(type) is { IsArray: false, Name: { } name } && context.Model.Find(new ElementId(EnumKind.KindId, name)) is { } found
                && bound.TextsOf(index).FirstOrDefault(text => !found.Get(EnumKind.Labels).Contains(text)) is { } unknown)
            {
                Report(ExpressionResolver.UnknownLabel, partition, ExpressionMessages.PGDT2034(found.Id, SqlLiteral.Quote(unknown)));
            }
        }
    }

    private static bool IsPossible(PartitionBound bound, string strategy, ImmutableArray<string?> types) => bound.Strategy switch
    {
        null => strategy != PartitionBound.Hash,
        PartitionBound.Hash => strategy == PartitionBound.Hash && bound.Division.Modulus > 0 && bound.Division.Remainder >= 0 && bound.Division.Remainder < bound.Division.Modulus,
        PartitionBound.Range => strategy == PartitionBound.Range && bound.Values.Length == types.Length && bound.End.Length == types.Length && !bound.IsEmpty(types),
        var other => strategy == other,
    };

    private void CheckOverlaps(string strategy, List<(Element Table, PartitionBound Bound)> partitions, ImmutableArray<string?> types)
    {
        var ordinary = partitions.Where(item => !item.Bound.IsDefault).ToList();
        foreach (var other in partitions.Where(item => item.Bound.IsDefault).Skip(1))
        {
            ReportOverlap(partitions.Find(item => item.Bound.IsDefault).Table, other.Table);
        }

        switch (strategy)
        {
            case PartitionBound.Range:
                // In order, one that shares rows with another also shares some with the next one.
                ordinary = [.. ordinary.OrderBy(item => item.Bound, Comparer<PartitionBound>.Create((first, second) => first.CompareStart(second, types)))];
                foreach (var (first, second) in ordinary.Zip(ordinary.Skip(1)).Where(pair => pair.First.Bound.Overlaps(pair.Second.Bound, types)))
                {
                    ReportOverlap(first.Table, second.Table);
                }

                break;
            case PartitionBound.List:
                var owners = new Dictionary<string, Element>(StringComparer.Ordinal);
                foreach (var (partition, bound) in ordinary)
                {
                    foreach (var value in bound.Values.Select(PartitionBound.KeyOf).Distinct(StringComparer.Ordinal))
                    {
                        if (!owners.TryAdd(value, partition))
                        {
                            ReportOverlap(owners[value], partition);
                            break;
                        }
                    }
                }

                break;
            default:
                foreach (var (index, item) in ordinary.Index())
                {
                    if (ordinary.Take(index).FirstOrDefault(other => other.Bound.Overlaps(item.Bound, types)).Table is { } other)
                    {
                        ReportOverlap(other, item.Table);
                    }
                }

                break;
        }
    }

    private void ReportOverlap(Element first, Element second) => Report(TableKind.Overlap, second, TableMessages.PGDT2051(first.Id, second.Id));

    /// <summary>The type of a column that several tables have must be the same in all of them.</summary>
    private void CheckColumns()
    {
        foreach (var parent in TableInheritance.ParentsOf(table).Select(context.Model.Find).OfType<Element>())
        {
            foreach (var column in parent.Children.Where(child => child.Id.Kind == ColumnKind.KindId))
            {
                if (context.Model.Find(ColumnKind.IdOf(table.Id.Name, column.Id.Name.Name)) is { } own
                    && (TypeOf(own) != TypeOf(column) || own.Get(ColumnKind.Collation) != column.Get(ColumnKind.Collation)))
                {
                    Report(TableKind.CannotMerge, own, TableMessages.PGDT2055(own.Id.Name.Name, table.Id, parent.Id));
                }
            }
        }

        static string? TypeOf(Element column) => column.Get(ColumnKind.Type) is { } type ? TypeNameNormalizer.Normalize(type) : null;
    }

    /// <summary>PostgreSQL accepts the same index twice, and would take the one of the script for the one that it needs.</summary>
    private void CheckIndexes()
    {
        var given = TableInheritance.IndexesOf(table, context.Model.Find).ToList();
        if (table.Children.FirstOrDefault(IsPrimaryKey) is { } second && given.Exists(IsPrimaryKey))
        {
            Report(ConstraintBinder.SecondPrimaryKey, second, ConstraintMessages.PGDT1028(table.Id));
            return;
        }

        foreach (var index in table.Children.Where(child => child.Id.Kind == IndexKind.KindId || ConstraintKind.HasIndex(child.Get(ConstraintKind.Type))))
        {
            if (given.Find(other => IsSame(index, other)) is { } same)
            {
                Report(TableKind.RepeatedIndex, index, TableMessages.PGDT2056(index.Id.Name.Name, table.Id, same.Id.Name.Name, TableKind.IdOf(same.Id.Name.Qualifier!)));
            }
        }

        static bool IsPrimaryKey(Element child) => child.Get(ConstraintKind.Type) == ConstraintKind.PrimaryKey;

        bool IsSame(Element index, Element other) => index.Id.Kind == other.Id.Kind && index.Get(ConstraintKind.Type) == other.Get(ConstraintKind.Type)
            && index.Get(IndexDefinition.Method) == other.Get(IndexDefinition.Method) && index.Get(IndexKind.IsUnique) == other.Get(IndexKind.IsUnique) && index.Get(IndexDefinition.Predicate) == other.Get(IndexDefinition.Predicate)
            && index.Get(ConstraintKind.Columns).SequenceEqual(TableInheritance.Translate(other.Get(ConstraintKind.Columns), table.Id))
            && IndexDefinition.KeysOf(index).Select(key => key.ToSql()).SequenceEqual(IndexDefinition.KeysOf(other).Select(key => key.ToSql()))
            && index.Get(IndexDefinition.Included).SequenceEqual(TableInheritance.Translate(other.Get(IndexDefinition.Included), table.Id));
    }

    private void CheckReferences()
    {
        if (table.Get(TableKind.IsUnlogged))
        {
            return;
        }

        foreach (var constraint in table.Children)
        {
            if (constraint.Get(ConstraintKind.References) is { } other && context.Model.Find(other)?.Get(TableKind.IsUnlogged) == true)
            {
                Report(TableKind.UnloggedReference, constraint, TableMessages.PGDT2058(table.Id, other));
            }
        }
    }

    private void Report(DiagnosticDescriptor descriptor, Element element, Message message) => context.Diagnostics.Add(new(descriptor, element.Origin, message));
}
