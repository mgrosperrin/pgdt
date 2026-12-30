using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Elements.Indexes;

namespace PGDT.Elements.Tables;

/// <summary>The statements that change a table, without its columns and its constraints.</summary>
internal sealed class TablePlan(Difference difference, PlanningContext context)
{
    private readonly ElementId _id = difference.Id;
    private readonly string _table = $"ALTER TABLE {difference.Id.Name.ToSql()}";

    /// <summary>The operations, in order.</summary>
    public IEnumerable<Operation> Operations()
    {
        switch (difference)
        {
            case { Kind: DifferenceKind.Drop, Target: { } dropped }:
                yield return Drop(dropped);
                yield break;
            case { Kind: DifferenceKind.Create, Source: { } created }:
                yield return new(_id, OperationKind.Create, Definition(created), TableMessages.PlanCreateTable(_id))
                {
                    Reason = created.Get(TableKind.PartitionOf) is { } parent && HasDefault(parent) ? TableMessages.ReasonDefaultPartition(parent) : null,
                };
                if (ReplicaIdentityOf(created) is { } identity && created.Get(TableKind.ReplicaIdentity) is not null)
                {
                    yield return identity;
                }

                break;
            case { Source: { } wanted, Target: { } current }:
                foreach (var operation in Alter(wanted, current))
                {
                    yield return operation;
                }

                break;
        }

        if (difference.Kind == DifferenceKind.Create ? difference.Source!.Comment is not null : difference.Find(ElementProperty.Comment) is not null)
        {
            yield return new(_id, OperationKind.Alter, $"COMMENT ON TABLE {_id.Name.ToSql()} IS {SqlLiteral.Quote(difference.Source!.Comment)}", TableMessages.PlanCommentTable(_id));
        }
    }

    private Operation Drop(Element current)
    {
        var name = current.Id.Name;
        var operation = new Operation(_id, OperationKind.Drop, $"DROP TABLE {name.ToSql()}", TableMessages.PlanDropTable(_id));
        if (current.Get(TableKind.PartitionStrategy) is null)
        {
            return operation with
            {
                DataLoss = TableMessages.RiskRows(_id),
                DataLossCondition = $"EXISTS (SELECT FROM {(ChildrenOf(current.Id).Any() ? "ONLY " : "")}{name.ToSql()})",
                DataLossTables = [name],
            };
        }

        // It has no rows itself, and the partitions that the project keeps leave it before.
        ImmutableArray<QualifiedName> lost = [.. LostPartitionsOf(current.Id).Where(table => table.Get(TableKind.PartitionStrategy) is null).Select(table => table.Id.Name)];
        return lost.IsEmpty ? operation : operation with
        {
            DataLoss = TableMessages.RiskRows(_id),
            DataLossCondition = string.Join(" OR ", lost.Select(partition => $"EXISTS (SELECT FROM {partition.ToSql()})")),
            DataLossTables = lost,
        };
    }

    private IEnumerable<Element> ChildrenOf(ElementId table) => context.Target.OfKind(TableKind.KindId).Where(other => TableInheritance.ParentsOf(other).Contains(table));

    private IEnumerable<Element> LostPartitionsOf(ElementId table) =>
        ChildrenOf(table).Where(partition => context.Source.Find(partition.Id) is null).SelectMany(partition => LostPartitionsOf(partition.Id).Prepend(partition));

    private bool HasDefault(ElementId parent) => ChildrenOf(parent).Any(partition => partition.Get(TableKind.Bound) == "DEFAULT");

    private IEnumerable<Operation> Alter(Element wanted, Element current)
    {
        foreach (var operation in Leave(wanted, current))
        {
            yield return operation;
        }

        if (difference.Find(TableKind.IsUnlogged) is not null)
        {
            // PostgreSQL writes all the rows again.
            yield return (wanted.Get(TableKind.IsUnlogged) ? Change("SET UNLOGGED", TableMessages.PlanSetUnlogged(_id)) : Change("SET LOGGED", TableMessages.PlanSetLogged(_id))) with
            {
                RequiresExclusiveLock = true,
                RunsAfter = AlsoLogged(wanted.Get(TableKind.IsUnlogged)),
            };
        }

        if (difference.Find(TableKind.AccessMethod) is not null)
        {
            yield return Change($"SET ACCESS METHOD {SqlIdentifier.Quote(wanted.Get(TableKind.AccessMethod) ?? TableKind.Heap)}", TableMessages.PlanStoreTable(_id)) with { RequiresExclusiveLock = true };
        }

        foreach (var operation in IndexPlan.AlterOptions(difference, _table, TableMessages.PlanAlterTableStorage(_id), tablespace => IndexMessages.PlanMoveIndex(_id, tablespace)))
        {
            yield return operation;
        }

        if (difference.Find(TableKind.ReplicaIdentity) is not null && ReplicaIdentityOf(wanted) is { } identity)
        {
            yield return identity;
        }

        foreach (var operation in Join(wanted, current))
        {
            yield return operation;
        }
    }

    /// <summary>
    /// The tables that change in the same way before this one: PostgreSQL never accepts a foreign key from a table with a
    /// journal to one without.
    /// </summary>
    private ImmutableArray<ElementId> AlsoLogged(bool isUnlogged)
    {
        var keys = context.Target.OfKind(ConstraintKind.KindId).Where(constraint => constraint.Get(ConstraintKind.References) is not null);
        var others = isUnlogged ? keys.Where(key => _id.Equals(key.Get(ConstraintKind.References))).Select(key => TableKind.IdOf(key.Id.Name.Qualifier!))
            : keys.Where(key => _id.Name.Equals(key.Id.Name.Qualifier)).Select(key => key.Get(ConstraintKind.References)!);

        // Nor can a table that keeps its rows have a foreign key to one that does not, until the key goes.
        var dropped = isUnlogged ? keys.Where(key => _id.Equals(key.Get(ConstraintKind.References)) && context.Source.Find(key.Id) is null).Select(key => key.Id) : [];
        return [.. dropped, .. others.Distinct().Where(other => !other.Equals(_id) && context.Source.Find(other)?.Get(TableKind.IsUnlogged) == isUnlogged && context.Target.Find(other)?.Get(TableKind.IsUnlogged) == !isUnlogged)];
    }

    /// <summary>The index that is the identity says so itself, once it is there.</summary>
    private Operation? ReplicaIdentityOf(Element table) => table.Get(TableKind.ReplicaIdentity) == TableKind.IndexIdentity ? null
        : Change($"REPLICA IDENTITY {table.Get(TableKind.ReplicaIdentity)?.ToUpperInvariant() ?? "DEFAULT"}", TableMessages.PlanSetReplicaIdentity(_id));

    /// <summary>First of all, so that others can take the rows that this table had, and so that its table can go.</summary>
    private IEnumerable<Operation> Leave(Element wanted, Element current)
    {
        var (parent, previous) = (wanted.Get(TableKind.PartitionOf), current.Get(TableKind.PartitionOf));
        if (previous is not null && (parent is null || MustMove(wanted, current)))
        {
            yield return new Operation(_id, OperationKind.Alter, $"ALTER TABLE {previous.Name.ToSql()} DETACH PARTITION {_id.Name.ToSql()}", TableMessages.PlanDetach(_id, previous)) with
            {
                Phase = OperationPhase.Early,
                BreaksElements = KeysTo(current),
            };
            foreach (var operation in DropDerived(current, name => parent is not null && parent.Equals(previous) && IsStillGiven(previous, name)))
            {
                yield return operation;
            }
        }

        var parents = wanted.Get(TableKind.Parents);
        var left = current.Get(TableKind.Parents).Where(table => !parents.Contains(table)).ToList();
        foreach (var table in left)
        {
            yield return Change($"NO INHERIT {table.Name.ToSql()}", TableMessages.PlanNoInherit(_id, table)) with { Phase = OperationPhase.Early };
        }

        if (left.Count > 0)
        {
            var kept = current.Get(TableKind.Parents).Where(parents.Contains).SelectMany(table => TargetChecksOf(table).Select(check => check.Id.Name.Name)).ToHashSet();
            foreach (var operation in DropDerived(current, name => kept.Contains(name.Name)))
            {
                yield return operation;
            }
        }
    }

    /// <summary>
    /// The foreign keys to a table that this one is a partition of. PostgreSQL does not let the partition go while they
    /// refer to its rows, even when it comes back.
    /// </summary>
    private ImmutableArray<ElementId> KeysTo(Element partition)
    {
        var tables = TableInheritance.AncestorsOf(partition, context.Target.Find).Select(table => table.Id).ToHashSet();
        return [.. context.Target.OfKind(ConstraintKind.KindId).Where(constraint => constraint.Get(ConstraintKind.References) is { } other && tables.Contains(other)).Select(constraint => constraint.Id)];
    }

    /// <summary>Whether a partition must leave its table and come back. The planner asks for it when it creates the table again.</summary>
    private bool MustMove(Element wanted, Element current) => TableInheritance.IsMoved(wanted, current, context.Comparison) || difference.Find(TableKind.PartitionOf) is not null;

    /// <summary>
    /// What PostgreSQL made for a partition stays when it leaves, and the project does not know it. It can already be gone,
    /// with the one of a partition that is between them.
    /// </summary>
    /// <param name="current">The partition.</param>
    /// <param name="mustStay">Whether the table would make the same again. PostgreSQL then finds it, instead of building it.</param>
    private IEnumerable<Operation> DropDerived(Element current, Func<QualifiedName, bool> mustStay)
    {
        foreach (var name in current.Get(TableKind.DerivedConstraints).Select(QualifiedName.Parse).Where(name => !mustStay(name)))
        {
            yield return Change($"DROP CONSTRAINT IF EXISTS {SqlIdentifier.Quote(name.Parts[0])}", TableMessages.PlanDropDerivedConstraint(name.Parts[0], _id)) with { Phase = OperationPhase.Early };
        }

        foreach (var name in current.Get(TableKind.DerivedIndexes).Select(QualifiedName.Parse).Where(name => !mustStay(name)))
        {
            yield return new Operation(_id, OperationKind.Alter, $"DROP INDEX IF EXISTS {_id.Name.Qualifier!.Append(name.Parts[0]).ToSql()}", TableMessages.PlanDropDerivedIndex(name.Parts[0], _id)) with { Phase = OperationPhase.Early };
        }
    }

    /// <summary>Whether the constraint or the index of the table from which another one comes stays as it is.</summary>
    /// <param name="parent">The table.</param>
    /// <param name="name">The name in the partition, then the name in the table.</param>
    private bool IsStillGiven(ElementId parent, QualifiedName name)
    {
        for (var table = context.Target.Find(parent); table is not null; table = table.Get(TableKind.PartitionOf) is { } next ? context.Target.Find(next) : null)
        {
            var origin = name.Name;
            if (table.Children.FirstOrDefault(child => child.Id.Name.Name == origin && child.Id.Kind is IndexKind.KindId or ConstraintKind.KindId) is { } found)
            {
                return context.IsUnchanged(found.Id);
            }

            if (table.Get(TableKind.DerivedConstraints).Concat(table.Get(TableKind.DerivedIndexes)).Select(QualifiedName.Parse).FirstOrDefault(item => item.Parts[0] == origin) is not { } derived)
            {
                return false;
            }

            name = derived;
        }

        return false;
    }

    /// <summary>Last of all, when nothing else has the rows and when both tables have the same columns.</summary>
    private IEnumerable<Operation> Join(Element wanted, Element current)
    {
        var (parent, previous) = (wanted.Get(TableKind.PartitionOf), current.Get(TableKind.PartitionOf));
        ImmutableArray<ElementId> joined = parent is not null ? previous is null || MustMove(wanted, current) ? [parent] : []
            : [.. wanted.Get(TableKind.Parents).Where(table => !current.Get(TableKind.Parents).Contains(table))];
        if (joined.IsEmpty)
        {
            yield break;
        }

        // PostgreSQL wants the checks to be there. It makes the keys and the indexes itself.
        var known = current.Get(TableKind.DerivedConstraints).Select(QualifiedName.Parse)
            .Where(name => parent is not null ? parent.Equals(previous) && IsStillGiven(parent, name) : current.Get(TableKind.Parents).Any(table => TargetChecksOf(table).Any(check => check.Id.Name.Name == name.Name)))
            .Select(name => name.Parts[0]).ToHashSet();
        foreach (var check in joined.Select(table => context.Source.Find(table)).OfType<Element>().SelectMany(table => ChecksOf(table, context.Source)).DistinctBy(check => check.Id.Name.Name).Where(check => !known.Contains(check.Id.Name.Name)))
        {
            yield return Change($"ADD {ConstraintKind.Definition(check)}", TableMessages.PlanAddCheck(check.Id.Name.Name, _id)) with { Phase = OperationPhase.Late, RequiresExclusiveLock = true };
        }

        foreach (var table in joined)
        {
            yield return parent is null
                ? Change($"INHERIT {table.Name.ToSql()}", TableMessages.PlanInherit(_id, table)) with { Phase = OperationPhase.Final }
                : new Operation(_id, OperationKind.Alter, $"ALTER TABLE {table.Name.ToSql()} ATTACH PARTITION {_id.Name.ToSql()} {wanted.Get(TableKind.Bound)}", TableMessages.PlanAttach(_id, table)) with
                {
                    Phase = OperationPhase.Final,
                    RequiresExclusiveLock = true,
                    Reason = TableMessages.ReasonAttach(),
                };
        }
    }

    private IEnumerable<Element> TargetChecksOf(ElementId table) => context.Target.Find(table) is { } found ? ChecksOf(found, context.Target) : [];

    private static IEnumerable<Element> ChecksOf(Element table, Model model) => table.Children
        .Where(child => child.Get(ConstraintKind.Type) == ConstraintKind.Check && !child.Get(ConstraintKind.IsNoInherit)).Concat(TableInheritance.ChecksOf(table, model.Find));

    private Operation Change(string action, Message description) => new(_id, OperationKind.Alter, $"{_table} {action}", description);

    private string Definition(Element table)
    {
        var parent = table.Get(TableKind.PartitionOf);
        var copies = !context.IsDefinition ? []
            : table.Children.Where(child => child.Id.Kind == ColumnKind.KindId && child.ImpliedBy is not null && !child.Get(ColumnKind.IsLocal)).OrderBy(column => column.Get(ColumnKind.Position)).Select(column => ColumnPlan.DefinitionOfCopy(column, context)).OfType<string>();
        var columns = parent is not null ? []
            : table.Children.Where(child => child.Id.Kind == ColumnKind.KindId && (child.ImpliedBy is null || child.Get(ColumnKind.IsLocal)))
                .OrderBy(column => column.Get(ColumnKind.Position)).Select(column => ColumnKind.Definition(column, context.PostgresVersion));
        var constraints = table.Children.Where(child => child.Id.Kind == ConstraintKind.KindId && (context.IsDefinition || child.Get(ConstraintKind.Type) != ConstraintKind.ForeignKey))
            .OrderBy(constraint => constraint.Get(ConstraintKind.Type) switch { ConstraintKind.PrimaryKey => 0, ConstraintKind.Unique => 1, ConstraintKind.Exclusion => 2, ConstraintKind.Check => 3, _ => 4 }).Select(ConstraintKind.Definition);
        ImmutableArray<string> lines = [.. copies.Concat(columns).Concat(constraints)];
        var body = lines.IsEmpty && parent is not null ? "" : $" ({string.Join(',', lines.Select(line => $"\n    {line}"))}\n)";
        return string.Concat(
            table.Get(TableKind.IsUnlogged) ? "CREATE UNLOGGED TABLE " : "CREATE TABLE ",
            _id.Name.ToSql(),
            parent is null ? body : $" PARTITION OF {parent.Name.ToSql()}{body} {table.Get(TableKind.Bound)}",
            table.Get(TableKind.Parents) is { IsEmpty: false } parents ? $" INHERITS ({string.Join(", ", parents.Select(item => item.Name.ToSql()))})" : "",
            table.Get(TableKind.PartitionStrategy) is { } strategy ? $" PARTITION BY {TableKind.PartitionKeyToSql(strategy, table)}" : "",
            table.Get(TableKind.AccessMethod) is { } method ? $" USING {SqlIdentifier.Quote(method)}" : "",
            IndexDefinition.OptionsToSql(table, "TABLESPACE"));
    }
}
