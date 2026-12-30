using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Elements.Expressions;

namespace PGDT.Elements.Tables;

/// <summary>Gives a table what it gets from the tables that it names after <c>PARTITION OF</c> or <c>INHERITS</c> (<c>MergeAttributes</c>).</summary>
internal sealed class TableMerge(ElementBuilder table, ExpansionContext context)
{
    private readonly bool _isPartition = table.Get(TableKind.Bound) is not null;

    /// <summary>Does the work, and replaces the names as written by the tables that they mean.</summary>
    public void Merge()
    {
        var parents = new List<Element>();
        foreach (var name in table.Get(TableKind.ParentNames).Select(QualifiedName.Parse))
        {
            if (FindParent(name) is { } found)
            {
                if (parents.Exists(parent => parent.Id.Equals(found.Id)))
                {
                    Report(TableKind.RepeatedParent, TableMessages.PGDT2066(table.Id, found.Id));
                    continue;
                }

                parents.Add(found);
            }
        }

        table.Set(TableKind.ParentNames, []);
        if (_isPartition)
        {
            table.Set(TableKind.PartitionOf, parents.FirstOrDefault()?.Id);

            // Since PostgreSQL 17, a partition is stored as its table says.
            table.Set(TableKind.AccessMethod, table.Get(TableKind.AccessMethod) ?? parents.FirstOrDefault()?.Get(TableKind.AccessMethod));
        }
        else
        {
            table.Set(TableKind.Parents, [.. parents.Select(parent => parent.Id)]);
        }

        MergeColumns(parents);
        MergeChecks(parents);
    }

    private Element? FindParent(QualifiedName name)
    {
        if (context.Find(new(TableKind.RelationScope, name)) is not { } found)
        {
            Report(ExpressionResolver.UnknownRelation, ExpressionMessages.PGDT2014(name));
            return null;
        }

        if (found.Id.Kind != TableKind.KindId)
        {
            Report(ConstraintResolver.NotTable, ConstraintMessages.PGDT2018(found.Id));
            return null;
        }

        if (!found.Get(TableKind.ParentNames).IsEmpty)
        {
            // It waits for this table: PGDT2021 says so. No column can come from itself, even through others.
            return null;
        }

        var isPartitioned = found.Get(TableKind.PartitionStrategy) is not null;
        if (_isPartition && !isPartitioned)
        {
            Report(TableKind.NotPartitioned, TableMessages.PGDT2053(table.Id, found.Id));
            return null;
        }

        if (!_isPartition && (isPartitioned || found.Get(TableKind.PartitionOf) is not null))
        {
            Report(TableKind.CannotInherit, TableMessages.PGDT2054(table.Id, found.Id));
            return null;
        }

        return found;
    }

    /// <summary>The columns of the others come first, in their order.</summary>
    private void MergeColumns(List<Element> parents)
    {
        var own = table.Children.Where(child => child.Id.Kind == ColumnKind.KindId).OrderBy(child => child.Get(ColumnKind.Position)).ToList();
        var position = 0;
        var merged = new HashSet<ElementId>();
        var explicitDefaults = own.Where(column => column.Get(ColumnKind.Default) is not null).Select(column => column.Id).ToHashSet();
        foreach (var parent in parents)
        {
            var keys = parent.Children.Where(child => child.Get(ConstraintKind.Type) == ConstraintKind.PrimaryKey).SelectMany(key => key.Get(ConstraintKind.Columns)).ToHashSet();
            foreach (var column in parent.Children.Where(child => child.Id.Kind == ColumnKind.KindId).OrderBy(child => child.Get(ColumnKind.Position)))
            {
                var id = ColumnKind.IdOf(table.Id.Name, column.Id.Name.Name);
                var isNotNull = column.Get(ColumnKind.IsNotNull) || keys.Contains(column.Id);
                if (!table.HasChild(id))
                {
                    table.AddChild(new ElementBuilder(id) { Origin = table.Origin }.Set(ColumnKind.Type, column.Get(ColumnKind.Type)).Set(ColumnKind.Collation, column.Get(ColumnKind.Collation)));
                }
                else if (!merged.Contains(id))
                {
                    // A partition only says what is different.
                    var named = table.Child(id);
                    var isStub = named.Get(ColumnKind.Type) is null;
                    named.Set(ColumnKind.IsLocal, !_isPartition && !isStub);
                    if (_isPartition || isStub)
                    {
                        named.Set(ColumnKind.Type, column.Get(ColumnKind.Type)).Set(ColumnKind.Collation, column.Get(ColumnKind.Collation));
                    }
                }

                var child = table.Child(id);
                child.Set(ColumnKind.IsNotNull, child.Get(ColumnKind.IsNotNull) || isNotNull);
                if (merged.Add(id))
                {
                    child.ImpliedBy = column.Id;
                    child.Set(ColumnKind.Position, ++position);
                    MergeValues(child, column, parent);
                }
                else if (!explicitDefaults.Contains(id) && child.Get(ColumnKind.Generated) == GeneratedOf(column, parent) && (!HasValue(child) || !HasValue(column.ToBuilder())))
                {
                    // Only one of the tables has a value.
                    MergeDefault(child, column);
                }
                else if (!explicitDefaults.Contains(id) && (child.Get(ColumnKind.Default) != column.Get(ColumnKind.Default) || SerialOf(child) != SerialOf(column) || child.Get(ColumnKind.Generated) != GeneratedOf(column, parent)))
                {
                    // Two tables do not agree.
                    Report(TableKind.CannotMerge, TableMessages.PGDT2055(id.Name.Name, table.Id, parent.Id));
                }
            }
        }

        foreach (var column in own.Where(column => !merged.Contains(column.Id)))
        {
            if (_isPartition || column.Get(ColumnKind.Type) is null)
            {
                if (parents.Count > 0)
                {
                    context.Diagnostics.Add(new(ExpressionResolver.UnknownColumn, column.Origin, ExpressionMessages.PGDT2012(column.Id.Name.Name, parents[0].Id)));
                }

                table.RemoveChild(column.Id);
                continue;
            }

            table.Child(column.Id).Set(ColumnKind.Position, ++position);
        }
    }

    private void MergeValues(ElementBuilder child, Element column, Element parent)
    {
        var generated = GeneratedOf(column, parent);
        if (child.Get(ColumnKind.Generated) is { } own ? own != generated : generated is not null && (child.Get(ColumnKind.Default) is not null || child.Get(ColumnKind.Identity) is not null))
        {
            Report(TableKind.CannotMerge, TableMessages.PGDT2055(child.Id.Name.Name, table.Id, parent.Id));
        }

        child.Set(ColumnKind.Generated, generated).Set(ColumnKind.IsVirtual, column.Get(ColumnKind.IsVirtual))
            .Set(ColumnKind.Storage, child.Get(ColumnKind.Storage) ?? column.Get(ColumnKind.Storage))
            .Set(ColumnKind.Compression, child.Get(ColumnKind.Compression) ?? column.Get(ColumnKind.Compression));
        MergeDefault(child, column);
    }

    private static bool HasValue(ElementBuilder column) => column.Get(ColumnKind.Default) is not null || column.Get(ColumnKind.SerialType) is not null || column.Get(ColumnKind.SerialColumn) is not null;

    private static void MergeDefault(ElementBuilder child, Element column)
    {
        if (child.Get(ColumnKind.Default) is null && child.Get(ColumnKind.SerialType) is null && child.Get(ColumnKind.Identity) is null)
        {
            // Both tables then use the sequence of a serial column.
            child.Set(ColumnKind.Default, column.Get(ColumnKind.Default)).Set(ColumnKind.SerialColumn, SerialOf(column));
        }
    }

    /// <summary>A check with the same name is the same one, or an error.</summary>
    private void MergeChecks(List<Element> parents)
    {
        var given = new Dictionary<string, Element>(StringComparer.Ordinal);
        foreach (var check in parents.SelectMany(parent => parent.Children.Concat(TableInheritance.ChecksOf(parent, id => context.Find(new(TableKind.RelationScope, id.Name)))))
            .Where(child => child.Get(ConstraintKind.Type) == ConstraintKind.Check && !child.Get(ConstraintKind.IsNoInherit)))
        {
            var id = ConstraintKind.IdOf(table.Id.Name, check.Id.Name.Name);
            if (!given.TryAdd(id.Name.Name, check) && TextOf(given[id.Name.Name]) != TextOf(check))
            {
                Report(TableKind.CheckConflict, TableMessages.PGDT2057(table.Id, id.Name.Name, TableKind.IdOf(check.Id.Name.Qualifier!)));
            }

            if (!table.HasChild(id))
            {
                continue;
            }

            var own = table.Child(id);
            if (own.Get(ConstraintKind.Type) == ConstraintKind.Check && !own.Get(ConstraintKind.IsNoInherit)
                && TableTemplate.WithoutTable(own.Get(ConstraintKind.Expression)!, table.Id.Name) == TextOf(check))
            {
                table.RemoveChild(id);
            }
            else
            {
                context.Diagnostics.Add(new(TableKind.CheckConflict, own.Origin, TableMessages.PGDT2057(table.Id, id.Name.Name, TableKind.IdOf(check.Id.Name.Qualifier!))));
            }
        }
    }

    private static string TextOf(Element check) => TableTemplate.WithoutTable(check.Get(ConstraintKind.Expression)!, check.Id.Name.Qualifier!);

    private static string? SerialOf(Element column) => column.Get(ColumnKind.SerialType) is null ? column.Get(ColumnKind.SerialColumn) : column.Id.Name.ToString();

    private static string? SerialOf(ElementBuilder column) => column.Get(ColumnKind.SerialColumn);

    private static string? GeneratedOf(Element column, Element parent) => column.Get(ColumnKind.Generated) is { } generated ? TableTemplate.WithoutTable(generated, parent.Id.Name) : null;

    private void Report(DiagnosticDescriptor descriptor, Message message) => context.Diagnostics.Add(new(descriptor, table.Origin, message));
}
