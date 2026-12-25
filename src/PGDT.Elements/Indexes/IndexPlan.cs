using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Elements.Tables;
using PGDT.Elements.Views;

namespace PGDT.Elements.Indexes;

/// <summary>The statements that change an index.</summary>
internal sealed class IndexPlan(Difference difference, PlanningContext context)
{
    // What a new type or a new value of a column does to an index: the old one cannot stay while the column changes.
    private static readonly ImmutableArray<ElementProperty> ColumnProperties = [ColumnKind.Type, ColumnKind.Collation, ColumnKind.Generated, ColumnKind.IsVirtual];

    private readonly ElementId _id = difference.Id;
    private readonly QualifiedName _schema = difference.Id.Name.Qualifier!.Qualifier!;

    /// <summary>The operations, in order.</summary>
    public IEnumerable<Operation> Operations() => difference switch
    {
        { Kind: DifferenceKind.Create, Source: { } wanted } => Create(wanted, isAfterDrop: false),
        { Kind: DifferenceKind.Drop, Target: { } current } => [Drop(current)],
        { Source: { } wanted, Target: { } current } => CanAlter() ? Alter(wanted, current)
            : CanSwap(current) ? Swap(wanted, current)
            : [Drop(current), .. Create(wanted, isAfterDrop: true)],
        _ => [],
    };

    /// <summary>The changes of what is after <c>WITH</c> and of the tablespace, which PostgreSQL makes in place.</summary>
    /// <param name="difference">An index, or a constraint that has one.</param>
    /// <param name="index">The name of the index.</param>
    public static IEnumerable<Operation> AlterOptions(Difference difference, QualifiedName index) =>
        AlterOptions(difference, $"ALTER INDEX {index.ToSql()}", IndexMessages.PlanAlterIndexStorage(difference.Id), tablespace => IndexMessages.PlanMoveIndex(difference.Id, tablespace));

    /// <summary>The same for anything that PostgreSQL stores.</summary>
    /// <param name="difference">The change.</param>
    /// <param name="statement">The start of the statement, with the name.</param>
    /// <param name="storage">What the change of the parameters does.</param>
    /// <param name="move">What the change of the tablespace does.</param>
    public static IEnumerable<Operation> AlterOptions(Difference difference, string statement, Core.Messages.Message storage, Func<string, Core.Messages.Message> move)
    {
        if (difference.Find(IndexDefinition.Storage) is not null)
        {
            var (wanted, current) = (IndexDefinition.StorageOf(difference.Source!), IndexDefinition.StorageOf(difference.Target!));
            var changed = wanted.Where(item => current.GetValueOrDefault(item.Key) != item.Value).ToImmutableSortedDictionary(StringComparer.Ordinal);
            var removed = current.Keys.Where(name => !wanted.ContainsKey(name)).ToList();
            if (!changed.IsEmpty)
            {
                yield return Change($"SET ({StorageParameters.ToSql(changed)})", storage);
            }

            if (removed.Count > 0)
            {
                yield return Change($"RESET ({string.Join(", ", removed.Select(name => new QualifiedName([.. name.Split('.')]).ToSql()))})", storage);
            }
        }

        if (difference.Find(IndexDefinition.Tablespace) is not null && difference.Source!.Get(IndexDefinition.Tablespace) is { } tablespace)
        {
            yield return Change($"SET TABLESPACE {SqlIdentifier.Quote(tablespace)}", move(tablespace)) with { RequiresExclusiveLock = true };
        }

        Operation Change(string action, Core.Messages.Message description) => new(difference.Id, OperationKind.Alter, $"{statement} {action}", description);
    }

    /// <summary>What makes an index the one with which replicas find the rows. Its opposite is about the table.</summary>
    /// <param name="index">An index, or a constraint that has one.</param>
    public static IEnumerable<Operation> SetReplicaIdentity(Element index)
    {
        if (index.Get(IndexDefinition.IsReplicaIdentity))
        {
            yield return new(index.Id, OperationKind.Alter, $"ALTER TABLE {index.Id.Name.Qualifier!.ToSql()} REPLICA IDENTITY USING INDEX {SqlIdentifier.Quote(index.Id.Name.Name)}", TableMessages.PlanSetReplicaIdentity(index.Id.Name.Qualifier!));
        }
    }

    /// <summary>Whether the partitions of a table have an index too. PostgreSQL can then neither build it beside, nor change its options.</summary>
    public static bool IsPartitioned(ElementId index, PlanningContext context) => context.Source.Find(TableKind.IdOf(index.Name.Qualifier!))?.Get(TableKind.PartitionStrategy) is not null;

    private bool CanAlter() => difference.Properties.All(item => ReferenceEquals(item.Property, ElementProperty.Comment) || ReferenceEquals(item.Property, IndexDefinition.IsReplicaIdentity)
        || (!IsPartitioned(_id, context) && (ReferenceEquals(item.Property, IndexDefinition.Storage) || ReferenceEquals(item.Property, IndexDefinition.Tablespace))));

    private IEnumerable<Operation> Alter(Element wanted, Element current)
    {
        foreach (var operation in AlterOptions(difference, IndexKind.NameInSchema(_id)))
        {
            yield return operation;
        }

        foreach (var operation in difference.Find(IndexDefinition.IsReplicaIdentity) is null ? [] : SetReplicaIdentity(wanted))
        {
            yield return operation;
        }

        if (difference.Find(ElementProperty.Comment) is not null)
        {
            yield return Comment(wanted);
        }
    }

    private IEnumerable<Operation> Create(Element wanted, bool isAfterDrop)
    {
        // A new table is empty, and nobody else sees it before the end of the transaction.
        var isConcurrent = context.Options.Get(IndexKind.CreateConcurrently) && FindTargetTable() is not null && !IsNeeded() && !IsPartitioned(_id, context);
        var phase = isConcurrent ? OperationPhase.Last : OperationPhase.Main;
        yield return new(_id, OperationKind.Create, Definition(wanted, _id.Name.Name, isConcurrent), IndexMessages.PlanCreateIndex(_id))
        {
            Phase = phase,
            NonTransactional = isConcurrent,

            // DROP INDEX locks the table until the end of the transaction.
            RequiresExclusiveLock = isAfterDrop && !isConcurrent,
        };
        foreach (var operation in SetReplicaIdentity(wanted))
        {
            yield return operation with { Phase = phase };
        }

        if (wanted.Comment is not null)
        {
            yield return Comment(wanted) with { Phase = phase };
        }
    }

    /// <summary>
    /// Whether a foreign key uses the index. It cannot stay without the index, and must not be missing while an index is
    /// built, so all of it is in one transaction.
    /// </summary>
    private bool IsNeeded() => HasDependents(context.Source, _id) || (difference.Target is { } current && HasDependents(context.Target, current.Id));

    private static bool HasDependents(Model model, ElementId id) => model.Dependencies.DependentsOf(id).Any();

    private Operation Drop(Element current) =>
        new(_id, OperationKind.Drop, $"DROP INDEX {_schema.Append(current.Id.Name.Name).ToSql()}", IndexMessages.PlanDropIndex(_id));

    /// <summary>Whether the new index can be built while the old one is in use.</summary>
    private bool CanSwap(Element current)
    {
        if (!context.Options.Get(IndexKind.CreateConcurrently) || FindTargetTable() is null || IsNeeded() || IsPartitioned(_id, context))
        {
            return false;
        }

        // An index that PostgreSQL does not use is only in the way. The old one stays until everything else is done, so what it uses must stay too.
        return !current.Get(IndexKind.IsInvalid) && context.Target.Dependencies.DependenciesOf(current.Id).All(dependency =>
            context.Source.Find(dependency.DependsOn) is { } wanted && context.Target.Find(dependency.DependsOn) is { } used
            && (used.Id.Kind != ColumnKind.KindId || ColumnProperties.All(property => Equals(wanted.ValueOf(property), used.ValueOf(property)))));
    }

    private IEnumerable<Operation> Swap(Element wanted, Element current)
    {
        var name = GeneratedName.Find(_id.Name.Name, null, "pgdt", candidate => IsTaken(context.Source, candidate) || IsTaken(context.Target, candidate));

        // It is not the index of the project yet, which only exists after the last step.
        yield return new(_id, OperationKind.Alter, Definition(wanted, name, isConcurrent: true), IndexMessages.PlanBuildIndex(_id, name)) { Phase = OperationPhase.Last, NonTransactional = true };
        yield return Drop(current) with { Phase = OperationPhase.Last };
        yield return new(_id, OperationKind.Create, $"ALTER INDEX {_schema.Append(name).ToSql()} RENAME TO {SqlIdentifier.Quote(_id.Name.Name)}", IndexMessages.PlanSwapIndex(name, _id)) { Phase = OperationPhase.Last };
        foreach (var operation in SetReplicaIdentity(wanted))
        {
            yield return operation with { Phase = OperationPhase.Last };
        }

        if (wanted.Comment is not null)
        {
            yield return Comment(wanted) with { Phase = OperationPhase.Last };
        }
    }

    private bool IsTaken(Model model, string name)
    {
        var full = _schema.Append(name);
        return model.Elements.Any(element => element.Id.Name.Equals(full)
            || element.Children.Any(child => child.Id.Name.Name == name && child.Id.Kind is IndexKind.KindId or ConstraintKind.KindId && IndexKind.NameInSchema(child.Id).Equals(full)));
    }

    /// <summary>The table before the deployment, or <see langword="null"/> when this deployment creates it.</summary>
    private Element? FindTargetTable()
    {
        var table = _id.Name.Qualifier!;
        return context.Target.Find(TableKind.IdOf(table)) ?? context.Target.Find(MaterializedViewKind.IdOf(table));
    }

    private Operation Comment(Element index) => new(
        _id, OperationKind.Alter, $"COMMENT ON INDEX {IndexKind.NameInSchema(_id).ToSql()} IS {SqlLiteral.Quote(index.Comment)}", IndexMessages.PlanCommentIndex(_id));

    private static string Definition(Element index, string name, bool isConcurrent)
    {
        var method = index.Get(IndexDefinition.Method)!;
        return string.Concat(
            index.Get(IndexKind.IsUnique) ? "CREATE UNIQUE INDEX " : "CREATE INDEX ",
            isConcurrent ? "CONCURRENTLY " : "",
            $"{SqlIdentifier.Quote(name)} ON {index.Id.Name.Qualifier!.ToSql()}",
            method == IndexMethod.Default ? "" : $" USING {SqlIdentifier.Quote(method)}",
            $" ({string.Join(", ", IndexDefinition.KeysOf(index).Select(key => key.ToSql()))})",
            IndexDefinition.IncludedToSql(index),
            index.Get(IndexKind.IsNullsNotDistinct) ? " NULLS NOT DISTINCT" : "",
            IndexDefinition.OptionsToSql(index, "TABLESPACE"),
            index.Get(IndexDefinition.Predicate) is { } predicate ? $" WHERE {predicate}" : "");
    }
}
