using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Elements.Expressions;
using PGDT.Elements.Indexes;
using PGDT.Elements.Sequences;
using PGDT.Elements.Types;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Elements.Tables;

/// <summary>A table. Its columns are children, with everything that is about one column.</summary>
public sealed class TableKind : IStatementBinder, ITemplateExpander, IImplicitElementSource, ICatalogReader, IElementPlanner, IElementRenamer, IComparisonGuard,
    IReferenceResolver, IElementValidator, IPropertyComparer, INameRewriter, IRiskAssessor
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "table";

    /// <summary>The set of names that tables, views, sequences and indexes share.</summary>
    public const string RelationScope = "relation";

    /// <summary>PGDT0018: what a database says about a table, and PGDT cannot write yet.</summary>
    public static readonly DiagnosticDescriptor UnreadClauses = new("PGDT0018", DiagnosticSeverity.Warning);

    /// <summary>PGDT1025: two columns with the same name.</summary>
    public static readonly DiagnosticDescriptor RepeatedColumn = new("PGDT1025", DiagnosticSeverity.Error);

    /// <summary>The value of <see cref="ReplicaIdentity"/> when an index is the identity, which says it itself.</summary>
    public const string IndexIdentity = "index";

    /// <summary>The usual way to store the rows.</summary>
    internal const string Heap = "heap";

    /// <summary>Whether the server forgets the rows when it stops badly, because it does not write them to its log.</summary>
    public static readonly ElementProperty<bool> IsUnlogged = ElementProperty.Flag("isUnlogged", TableMessages.TablePropertyUnlogged());

    /// <summary>The way to store the rows, when it is not the usual one.</summary>
    public static readonly ElementProperty<string?> AccessMethod = ElementProperty.Text("accessMethod", TableMessages.TablePropertyAccessMethod());

    /// <summary>What replicas use to find a row: <c>full</c>, <c>nothing</c> or <see cref="IndexIdentity"/>. Without it, the primary key.</summary>
    public static readonly ElementProperty<string?> ReplicaIdentity = ElementProperty.Text("replicaIdentity", TableMessages.TablePropertyReplicaIdentity());

    /// <summary>How the table chooses the partition of a row: <c>range</c>, <c>list</c> or <c>hash</c>. Without it, the table has rows itself.</summary>
    public static readonly ElementProperty<string?> PartitionStrategy = ElementProperty.Text("partitionStrategy", TableMessages.TablePropertyPartitionStrategy());

    /// <summary>The columns and expressions by which the table is partitioned: see <see cref="IndexKey"/>.</summary>
    public static readonly ElementProperty<ImmutableArray<PropertyValue>> PartitionKeys = ElementProperty.List("partitionKeys", TableMessages.TablePropertyPartitionKeys());

    /// <summary>The table that this one is a partition of.</summary>
    public static readonly ElementProperty<ElementId?> PartitionOf = ElementProperty.Reference("partitionOf", TableMessages.TablePropertyPartitionOf());

    /// <summary>The rows of the partition: see <see cref="PartitionBound"/>.</summary>
    public static readonly ElementProperty<string?> Bound = ElementProperty.Text("bound", TableMessages.TablePropertyBound());

    /// <summary>The tables of <c>INHERITS</c>.</summary>
    public static readonly ElementProperty<ImmutableArray<ElementId>> Parents = ElementProperty.ReferenceList("parents", TableMessages.TablePropertyParents());

    /// <summary>The names after <c>INHERITS</c> or <c>PARTITION OF</c>, until the tables are known.</summary>
    internal static readonly ElementProperty<ImmutableArray<string>> ParentNames =
        ElementProperty.TextList("parentNames", TableMessages.TablePropertyParents(), PropertyComparison.NotCompared);

    /// <summary>The name of the index of <c>REPLICA IDENTITY USING INDEX</c>, until the index has it.</summary>
    internal static readonly ElementProperty<string?> ReplicaIndex =
        ElementProperty.Text("replicaIndex", TableMessages.TablePropertyReplicaIdentity(), PropertyComparison.NotCompared);

    /// <summary>
    /// In a database, the constraints that PostgreSQL made because another table has them: the name here, then the name
    /// there. They are not elements, but stay when the table leaves the other one.
    /// </summary>
    internal static readonly ElementProperty<ImmutableArray<string>> DerivedConstraints =
        ElementProperty.TextList("derivedConstraints", TableMessages.TablePropertyDerived(), PropertyComparison.NotCompared);

    /// <summary>The same for indexes that no constraint has.</summary>
    internal static readonly ElementProperty<ImmutableArray<string>> DerivedIndexes =
        ElementProperty.TextList("derivedIndexes", TableMessages.TablePropertyDerived(), PropertyComparison.NotCompared);

    /// <summary>
    /// In a database, the checks among <see cref="DerivedConstraints"/> that the table also has by itself: they stay when
    /// the check of the other table goes. A table that starts to inherit has them, because PostgreSQL wants them before.
    /// </summary>
    internal static readonly ElementProperty<ImmutableArray<string>> LocalChecks =
        ElementProperty.TextList("localChecks", TableMessages.TablePropertyDerived(), PropertyComparison.NotCompared);

    /// <summary>PGDT1046: a clause that a partitioned table cannot have.</summary>
    public static readonly DiagnosticDescriptor NotForPartitioned = new("PGDT1046", DiagnosticSeverity.Error);

    /// <summary>PGDT1047: a clause that a partition cannot have.</summary>
    public static readonly DiagnosticDescriptor NotForPartition = new("PGDT1047", DiagnosticSeverity.Error);

    /// <summary>PGDT2050: a bound that does not go with the key of the table.</summary>
    public static readonly DiagnosticDescriptor WrongBound = new("PGDT2050", DiagnosticSeverity.Error);

    /// <summary>PGDT2051: two partitions with the same rows.</summary>
    public static readonly DiagnosticDescriptor Overlap = new("PGDT2051", DiagnosticSeverity.Error);

    /// <summary>PGDT2052: a unique key without the partition key.</summary>
    public static readonly DiagnosticDescriptor KeyWithoutPartitionKey = new("PGDT2052", DiagnosticSeverity.Error);

    /// <summary>PGDT2053: a partition of an ordinary table.</summary>
    public static readonly DiagnosticDescriptor NotPartitioned = new("PGDT2053", DiagnosticSeverity.Error);

    /// <summary>PGDT2054: <c>INHERITS</c> with a partitioned table.</summary>
    public static readonly DiagnosticDescriptor CannotInherit = new("PGDT2054", DiagnosticSeverity.Error);

    /// <summary>PGDT2066: the same table twice after <c>INHERITS</c>.</summary>
    public static readonly DiagnosticDescriptor RepeatedParent = new("PGDT2066", DiagnosticSeverity.Error);

    /// <summary>PGDT2055: a column that is not the same in two tables that share it.</summary>
    public static readonly DiagnosticDescriptor CannotMerge = new("PGDT2055", DiagnosticSeverity.Error);

    /// <summary>PGDT2056: an index that the partition gets anyway.</summary>
    public static readonly DiagnosticDescriptor RepeatedIndex = new("PGDT2056", DiagnosticSeverity.Warning);

    /// <summary>PGDT2057: another constraint with the name of an inherited one.</summary>
    public static readonly DiagnosticDescriptor CheckConflict = new("PGDT2057", DiagnosticSeverity.Error);

    /// <summary>PGDT2058: a foreign key to a table that can lose its rows.</summary>
    public static readonly DiagnosticDescriptor UnloggedReference = new("PGDT2058", DiagnosticSeverity.Error);

    /// <summary>The clauses <c>LIKE</c>, until the tables that they copy are known.</summary>
    internal static readonly ElementProperty<ImmutableArray<string>> Templates =
        ElementProperty.TextList("templates", TableMessages.TableDisplayName(), PropertyComparison.NotCompared);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => TableMessages.TableDisplayName();

    /// <inheritdoc />
    public string NameScope => RelationScope;

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties =>
    [
        Templates, ParentNames, IsUnlogged, AccessMethod, IndexDefinition.Storage, IndexDefinition.Tablespace, ReplicaIdentity, ReplicaIndex,
        PartitionStrategy, PartitionKeys, PartitionOf, Bound, Parents, DerivedConstraints, DerivedIndexes, LocalChecks,
    ];

    /// <inheritdoc />
    public string DocumentationPage => "objects/tables.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements =>
    [
        StatementShape.Of<CreateStmt>(), StatementShape.Of<CommentStmt>(ObjectType.ObjectTable),
        StatementShape.OfAlterTable(ObjectType.ObjectTable, AlterTableType.AtReplicaIdentity), StatementShape.OfAlterTable(ObjectType.ObjectTable, AlterTableType.AtSetStatistics),
    ];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(TableKind), "tables.sql", (row, context) =>
        {
            var table = context.Define(IdOf(new(row.GetString(2), row.GetString(3))), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)));
            table.Comment = row.IsDBNull(4) ? null : row.GetString(4);
            if (row.GetFieldValue<string[]>(5) is { Length: > 0 } clauses)
            {
                context.Diagnostics.Add(new(UnreadClauses, null, TableMessages.PGDT0018(table.Id, string.Join(", ", clauses))));
            }

            var storage = StorageParameters.None.SetItems(row.GetFieldValue<string[]>(6).Select(option => option.Split('=', 2)).Select(option => KeyValuePair.Create(option[0], option.ElementAtOrDefault(1) ?? "true")));
            table.Set(IndexDefinition.Storage, StorageParameters.ToValue(StorageParameters.Normalize(Heap, storage)).Entries)
                .Set(AccessMethod, row.IsDBNull(7) ? null : row.GetString(7))
                .Set(IndexDefinition.Tablespace, row.IsDBNull(8) ? null : row.GetString(8))
                .Set(IsUnlogged, row.GetBoolean(9))
                .Set(ReplicaIdentity, row.GetString(10) switch { "f" => "full", "n" => "nothing", "i" => IndexIdentity, _ => null });
            if (!row.IsDBNull(11))
            {
                ReadPartitionKey(table, row.GetString(11));
            }

            ImmutableArray<ElementId> parents = [.. row.GetFieldValue<string[]>(13).Zip(row.GetFieldValue<string[]>(14), (schema, name) => IdOf(new(schema, name)))];
            if (row.IsDBNull(12))
            {
                table.Set(Parents, parents);
            }
            else
            {
                table.Set(PartitionOf, parents.FirstOrDefault()).Set(Bound, PartitionBound.Parse(row.GetString(12))?.ToString() ?? row.GetString(12));
            }

            table.Set(DerivedConstraints, Pairs(row.GetFieldValue<string[]>(15), row.GetFieldValue<string[]>(16)))
                .Set(DerivedIndexes, Pairs(row.GetFieldValue<string[]>(17), row.GetFieldValue<string[]>(18)))
                .Set(LocalChecks, [.. row.GetFieldValue<string[]>(19)]);

            static ImmutableArray<string> Pairs(string[] names, string[] origins) => [.. names.Zip(origins, (name, origin) => new QualifiedName(name, origin).ToString())];
        }),
    ];

    /// <summary>A table is also the type of its rows.</summary>
    public IEnumerable<TakenName> GetOtherNames(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return [new(TypeNames.Scope, element.Id.Name) { IsReference = true }];
    }

    /// <summary>The id of a table.</summary>
    public static ElementId IdOf(QualifiedName name) => new(KindId, name);

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        if (statement.Statement is CommentStmt comment)
        {
            context.Supplement(new(NameScope, new([.. comment.Object.List.Items.Select(item => item.String.Sval)])) { Kind = KindId }, statement.GetNameSpanAfter("TABLE"))
                .Comment = comment.Comment;
            return;
        }

        if (statement.Statement is AlterTableStmt alter)
        {
            BindAlter(alter, statement, context);
            return;
        }

        var create = (CreateStmt)statement.Statement;
        var table = context.Define(
            IdOf(context.QualifyNew(create.Relation.Schemaname, create.Relation.Relname)), statement.GetNameSpan(create.Relation.Location) ?? statement.Span);
        BindClauses(table, create, statement, context);
        var constraints = new ConstraintBinder(table, statement, context);
        var notNull = new List<Constraint>();
        var templates = new List<TableTemplate>();
        var position = 0;
        foreach (var node in create.TableElts)
        {
            if (node.ColumnDef is { } column)
            {
                if (table.HasChild(ColumnKind.IdOf(table.Id.Name, column.Colname)))
                {
                    context.Diagnostics.Add(new(RepeatedColumn, context.Locate(statement.GetTokenSpan(column.Location) ?? statement.Span), TableMessages.PGDT1025(table.Id, column.Colname)));
                    continue;
                }

                ColumnKind.Bind(table, column, ++position, statement, context);
                constraints.BindColumn(column.Colname, column.Constraints.Select(item => item.Constraint));
            }
            else if (node.TableLikeClause is { } like)
            {
                var name = like.Relation.Schemaname.Length == 0 ? new QualifiedName(like.Relation.Relname) : new(like.Relation.Schemaname, like.Relation.Relname);
                templates.Add(new(++position, (TableTemplate.Part)like.Options, name));
            }
            else if (node.Constraint is { } constraint)
            {
                switch (constraint.Contype)
                {
                    case ConstrType.ConstrNotnull:
                        notNull.Add(constraint);
                        break;
                    default:
                        constraints.Bind(constraint);
                        break;
                }
            }
        }

        table.Set(Templates, [.. templates.Select(template => template.ToString())]);
        foreach (var constraint in notNull)
        {
            ColumnKind.BindNotNull(table, constraint, statement, context);
        }

        foreach (var item in table.Children.Where(child => child.Get(ColumnKind.NotNullName) is not null).OrderBy(child => child.Get(ColumnKind.Position)))
        {
            var name = item.Get(ColumnKind.NotNullName)!;
            if (table.HasChild(ConstraintKind.IdOf(table.Id.Name, name)) || table.Children.Any(other => other.Get(ColumnKind.NotNullName) == name && other.Get(ColumnKind.Position) < item.Get(ColumnKind.Position)))
            {
                context.Diagnostics.Add(new(ConstraintBinder.RepeatedName, item.Origin, ConstraintMessages.PGDT1027(table.Id, name)));
            }
        }

        if (constraints.UnnamedCount > 0)
        {
            context.Diagnostics.Add(new(ConstraintBinder.Unnamed, table.Origin, ConstraintMessages.PGDT1033(table.Id, constraints.UnnamedCount)));
        }
    }

    /// <summary>What <c>CREATE TABLE</c> cannot say, in one or several commands.</summary>
    private static void BindAlter(AlterTableStmt alter, ParsedStatement statement, BindingContext context)
    {
        var target = new ElementTarget(RelationScope, NameOf(alter.Relation)) { Kind = KindId };
        var span = statement.GetNameSpan(alter.Relation.Location) ?? statement.Span;
        foreach (var command in alter.Cmds.Select(node => node.AlterTableCmd))
        {
            switch (command.Subtype)
            {
                case AlterTableType.AtReplicaIdentity:
                    var identity = command.Def!.ReplicaIdentityStmt;
                    context.Supplement(target, span).Set(ReplicaIdentity, identity.IdentityType switch { "f" => "full", "n" => "nothing", "i" => IndexIdentity, _ => null })
                        .Set(ReplicaIndex, identity.IdentityType == "i" ? identity.Name : null);
                    break;
                case AlterTableType.AtSetStatistics when command.Name.Length > 0:
                    long? statistics = command.Def?.Integer?.Ival;
                    context.Supplement(new(ColumnKind.KindId, new(command.Name), Parent: target), span).Set(ColumnKind.Statistics, statistics < 0 ? null : statistics).Set(ColumnKind.IsStatisticsAlone, !alter.Relation.Inh);
                    break;
                case AlterTableType.AtSetStatistics:
                    // The columns of an index have no names.
                    UnsupportedClause.Report("ALTER COLUMN 1 SET STATISTICS", alter.Relation.Location, statement, context);
                    break;
            }
        }
    }

    private static void ReadPartitionKey(ElementBuilder table, string sql)
    {
        if (PostgresSqlParser.Instance.ParseScript(SourceText.From($"CREATE TABLE t () PARTITION BY {sql}")).Statements is [{ Statement: CreateStmt { Partspec: { } key } }])
        {
            BindPartitionKey(table, key);
            table.Set(PartitionKeys, [.. IndexKey.Read(table.Get(PartitionKeys)).Select(item => IndexResolver.WithSchemas(item).ToValue())]);
        }
    }

    /// <summary>The tables that <c>LIKE</c> copies, and those that give their columns.</summary>
    public ImmutableArray<ElementTarget> GetTemplates(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return [.. element.Get(Templates).Select(text => TableTemplate.Parse(text).Target), .. element.Get(ParentNames).Select(name => new ElementTarget(RelationScope, QualifiedName.Parse(name)))];
    }

    /// <summary>Copies them.</summary>
    public void Expand(ElementBuilder element, ExpansionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);

        // From the last one, so that the positions of the others stay right.
        foreach (var template in element.Get(Templates).Select(TableTemplate.Parse).Reverse())
        {
            template.Expand(element, context);
        }

        element.Set(Templates, []);
        if (!element.Get(ParentNames).IsEmpty)
        {
            new TableMerge(element, context).Merge();
        }
    }

    /// <summary>Finds what the partition key uses, and what the table needs before it.</summary>
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        if (element.Get(PartitionOf) is { } parent)
        {
            // PostgreSQL drops it with its table.
            context.AddDependency(element.Id, parent, DependencyKind.Automatic, location: element.Origin);
        }

        foreach (var other in element.Get(Parents))
        {
            context.AddDependency(element.Id, other, location: element.Origin);
        }

        if (element.Get(ReplicaIndex) is { } index)
        {
            if (!element.Children.Any(child => child.Id.Name.Name == index && (child.Id.Kind == IndexKind.KindId || ConstraintKind.HasIndex(child.Get(ConstraintKind.Type)))))
            {
                context.Diagnostics.Add(new(IndexDefinition.NoReplicaIndex, element.Origin, IndexMessages.PGDT2048(index, element.Id)));
            }

            element.Set(ReplicaIndex, null);
        }

        if (element.Get(PartitionStrategy) is { } strategy)
        {
            // What it uses of itself is not a dependency: PostgreSQL has other rules for these columns.
            var inner = new ResolutionContext(context.Symbols, context.Options, context.Symbols.Find(element.Id), context.Services);
            element.Set(PartitionKeys, new IndexResolver(element, inner).Resolve(element.Get(PartitionKeys), strategy == PartitionBound.Hash ? "hash" : IndexMethod.Default));
            context.Diagnostics.AddRange(inner.Diagnostics.ToImmutable());
            foreach (var dependency in inner.Dependencies.Where(dependency => !dependency.DependsOn.Equals(element.Id) && !element.HasChild(dependency.DependsOn)))
            {
                context.AddDependency(dependency.Dependent, dependency.DependsOn, dependency.Kind, dependency.IsBreakable, dependency.Location);
            }
        }
    }

    /// <inheritdoc />
    public void Validate(Element element, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        new TableValidator(element, context).Validate();
    }

    /// <inheritdoc />
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(before);
        element.Set(PartitionKeys, IndexDefinition.RewriteKeys(element.Get(PartitionKeys), new SqlNames(names, before.Id.Name)));
        if (names.From.Kind == EnumKind.LabelKind && before.Get(PartitionOf) is { } parent && names.Before?.Find(parent) is { } table && PartitionBound.Parse(before.Get(Bound)) is { } bound)
        {
            // Nothing in a bound says its type.
            var types = TableInheritance.KeyTypesOf(table, names.Before);
            var renamed = types.Select((type, index) => (type, index)).Where(key => key.type is not null && TypeNames.NameOf(key.type).Name is { } name && name.Equals(names.From.Name.Qualifier))
                .Aggregate(bound, (current, key) => current.Replace(key.index, names.From.Name.Name, names.To.Name.Name));
            element.Set(Bound, renamed == bound || renamed.ToString() == bound.ToString() ? before.Get(Bound) : renamed.ToString());
        }
    }

    /// <inheritdoc />
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(context);
        return ReferenceEquals(definition, IndexDefinition.Tablespace) ? IndexComparison.Compare(definition, source, target, context)
            : ReferenceEquals(definition, PartitionKeys) ? IndexComparison.CompareKeys(IndexKey.Read(source.Get(PartitionKeys)), IndexKey.Read(target.Get(PartitionKeys)), source, target, context)
            : ReferenceEquals(definition, Bound) && source.Get(Bound) is not null && target.Get(Bound) is not null ? TableInheritance.CompareBounds(source, target, context)
            : ReferenceEquals(definition, Parents) && source.Get(Parents).ToHashSet().SetEquals(target.Get(Parents)) ? ComparisonResult.Equal
            : null;
    }

    /// <summary>PostgreSQL cannot partition a table that exists, nor in another way.</summary>
    public bool MustReplace(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        return TableInheritance.IsReplaced(difference.Id, context.Comparison);
    }

    /// <summary>The rows that a partition would have to take or to give.</summary>
    public IEnumerable<DifferenceRisk> AssessRisks(Difference difference, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        if (difference.Source?.Get(PartitionOf) is not { } parent)
        {
            yield break;
        }

        if (difference.Target is not null && (difference.Find(PartitionOf) is not null || difference.Find(Bound) is { IsUnverifiable: false }))
        {
            yield return new(RiskKind.Refusal, TableMessages.RiskMoveRows(difference.Id));
        }

        if ((difference.Target is null || difference.Find(Bound) is { IsUnverifiable: false }) && context.Target.OfKind(KindId).Any(other => parent.Equals(other.Get(PartitionOf)) && !other.Id.Equals(difference.Id) && other.Get(Bound) == "DEFAULT"))
        {
            yield return new(RiskKind.Refusal, TableMessages.RiskDefaultRows(parent, difference.Id));
        }
    }

    /// <summary>The sequences of the <c>serial</c> columns.</summary>
    public IEnumerable<ElementBuilder> GetImplicitElements(Element element, NamingContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        var taken = new HashSet<QualifiedName>();
        foreach (var column in element.Children.Where(child => child.Get(ColumnKind.SerialType) is not null).OrderBy(child => child.Get(ColumnKind.Position)))
        {
            var name = GeneratedName.Find(element.Id.Name.Name, column.Id.Name.Name, "seq",
                candidate => element.Id.Name.Qualifier!.Append(candidate) is var full && (context.IsUsed(RelationScope, full) || !taken.Add(full)));
            yield return SequenceKind.Set(
                new(new(SequenceKind.KindId, element.Id.Name.Qualifier!.Append(name))) { ImpliedBy = column.Id, Origin = column.Origin },
                SequenceOptions.Default(column.Get(ColumnKind.SerialType)!)).Set(SequenceKind.OwnedBy, column.Id);
        }
    }

    /// <summary>The order of the columns counts where an expression writes a row.</summary>
    public IEnumerable<ComparisonProblem> Check(Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(context);
        return RowOrder.Check(source, target, ColumnKind.KindId, ColumnKind.Position, context);
    }

    /// <inheritdoc />
    public bool CanMove(Element element) => true;

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER TABLE {element.Id.Name.ToSql()} RENAME TO {SqlIdentifier.Quote(newId.Name.Name)}", TableMessages.PlanRenameTable(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Move(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER TABLE {element.Id.Name.ToSql()} SET SCHEMA {SqlIdentifier.Quote(newId.Name.Parts[0])}", TableMessages.PlanMoveTable(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        return new TablePlan(difference, context).Operations();
    }

    /// <summary>Reads what is after the columns.</summary>
    private static void BindClauses(ElementBuilder table, CreateStmt create, ParsedStatement statement, BindingContext context)
    {
        if (create.OfTypename is not null)
        {
            UnsupportedClause.Report("OF", create.Relation.Location, statement, context);
        }

        table.Set(IsUnlogged, create.Relation.Relpersistence == "u").Set(ParentNames, [.. create.InhRelations.Select(node => NameOf(node.RangeVar).ToString())]);
        if (create.Partbound is { } bound)
        {
            table.Set(Bound, PartitionBound.Of(bound).ToString());
        }

        if (create.Partspec is { } key)
        {
            BindPartitionKey(table, key);
            foreach (var (isUsed, clause) in new[]
            {
                (key.Strategy == PgSqlParser.PartitionStrategy.List && key.PartParams.Count > 1, "PARTITION BY LIST (a, b)"),
                (table.Get(IsUnlogged), "UNLOGGED"),
                (create.Options.Count > 0, "WITH"),
            })
            {
                if (isUsed)
                {
                    context.Diagnostics.Add(new(NotForPartitioned, table.Origin, TableMessages.PGDT1046(table.Id, clause)));
                }
            }

            if (create.AccessMethod.Length > 0)
            {
                UnsupportedClause.RequireVersion(17, "PARTITION BY ... USING", create.Relation.Location, statement, context);
            }
        }

        var method = create.AccessMethod.Length == 0 ? Heap : create.AccessMethod;
        table.Set(AccessMethod, method == Heap ? null : method).Set(IndexDefinition.Tablespace, create.Tablespacename.Length == 0 ? null : create.Tablespacename);

        // PostgreSQL still accepts it, and it means nothing.
        List<Node> options = [.. create.Options.Where(option => option.DefElem.Defname != "oids")];
        IndexDefinition.SetStorage(table, method, options);
        IndexDefinition.CheckStorage(method, options, table, statement, context);
    }

    private static QualifiedName NameOf(RangeVar relation) => relation.Schemaname.Length == 0 ? new(relation.Relname) : new(relation.Schemaname, relation.Relname);

    private static void BindPartitionKey(ElementBuilder table, PartitionSpec key) => table
        .Set(PartitionStrategy, key.Strategy switch { PgSqlParser.PartitionStrategy.List => PartitionBound.List, PgSqlParser.PartitionStrategy.Hash => PartitionBound.Hash, _ => PartitionBound.Range })
        .Set(PartitionKeys, [.. key.PartParams.Select(node => node.PartitionElem).Select(item => IndexKey.Bind(table.Id.Name, new() { Name = item.Name, Expr = item.Expr, Collation = { item.Collation }, Opclass = { item.Opclass } }).ToValue())]);

    /// <summary>What is after <c>PARTITION BY</c>.</summary>
    internal static string PartitionKeyToSql(string strategy, Element table) => $"{strategy.ToUpperInvariant()} ({string.Join(", ", IndexKey.Read(table.Get(PartitionKeys)).Select(key => key.ToSql()))})";
}
