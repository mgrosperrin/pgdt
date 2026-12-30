using System.Collections.Immutable;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Indexes;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Elements.Constraints;

/// <summary>A constraint of a table: a primary key, a unique constraint, an exclusion constraint, a check or a foreign key.</summary>
/// <remarks><c>NOT NULL</c> is a property of the column, although PostgreSQL 18 makes it a constraint.</remarks>
public sealed class ConstraintKind : IStatementBinder, INameGenerator, IReferenceResolver, ICatalogReader, IPropertyComparer, IElementPlanner, IElementRenamer, INameRewriter
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "constraint";

    /// <summary>The values of <see cref="Type"/>.</summary>
    public const string PrimaryKey = "primary key", Unique = "unique", Check = "check", ForeignKey = "foreign key", Exclusion = "exclusion";

    /// <summary>The names of the constraints of a schema. Two tables can use the same one, but PostgreSQL never generates a name that is there.</summary>
    internal const string SchemaScope = "constraint-in-schema";

    /// <summary>What it is.</summary>
    public static readonly ElementProperty<string?> Type = ElementProperty.Text("type", ConstraintMessages.ConstraintPropertyType());

    /// <summary>The columns of a key, in order. Empty for a check, and for an exclusion constraint, which has <see cref="IndexDefinition.Keys"/>.</summary>
    public static readonly ElementProperty<ImmutableArray<ElementId>> Columns = ElementProperty.ReferenceList("columns", ConstraintMessages.ConstraintPropertyColumns());

    /// <summary>The condition of a check.</summary>
    public static readonly ElementProperty<string?> Expression = ElementProperty.Sql("expression", ConstraintMessages.ConstraintPropertyExpression());

    /// <summary>Whether tables that inherit from this one do not have the check.</summary>
    public static readonly ElementProperty<bool> IsNoInherit = ElementProperty.Flag("isNoInherit", ConstraintMessages.ConstraintPropertyNoInherit());

    /// <summary>Whether a unique constraint accepts NULL only once.</summary>
    public static readonly ElementProperty<bool> IsNullsNotDistinct = ElementProperty.Flag("isNullsNotDistinct", ConstraintMessages.ConstraintPropertyNullsNotDistinct());

    /// <summary>Whether a transaction can ask to check it at its end.</summary>
    public static readonly ElementProperty<bool> IsDeferrable = ElementProperty.Flag("isDeferrable", ConstraintMessages.ConstraintPropertyDeferrable());

    /// <summary>Whether it is checked at the end of the transaction, unless the transaction says otherwise.</summary>
    public static readonly ElementProperty<bool> IsInitiallyDeferred = ElementProperty.Flag("isInitiallyDeferred", ConstraintMessages.ConstraintPropertyInitiallyDeferred());

    /// <summary>The table that a foreign key references.</summary>
    public static readonly ElementProperty<ElementId?> References = ElementProperty.Reference("references", ConstraintMessages.ConstraintPropertyReferences());

    /// <summary>The columns that a foreign key references, in the order of <see cref="Columns"/>.</summary>
    public static readonly ElementProperty<ImmutableArray<ElementId>> ReferencedColumns =
        ElementProperty.ReferenceList("referencedColumns", ConstraintMessages.ConstraintPropertyReferencedColumns());

    /// <summary>Whether a foreign key refuses that only some of its columns are NULL.</summary>
    public static readonly ElementProperty<bool> IsMatchFull = ElementProperty.Flag("isMatchFull", ConstraintMessages.ConstraintPropertyMatchFull());

    /// <summary>What a change of the referenced key does, such as <c>cascade</c>. Nothing for <c>NO ACTION</c>.</summary>
    public static readonly ElementProperty<string?> OnUpdate = ElementProperty.Text("onUpdate", ConstraintMessages.ConstraintPropertyOnUpdate());

    /// <summary>What the end of the referenced row does. Nothing for <c>NO ACTION</c>.</summary>
    public static readonly ElementProperty<string?> OnDelete = ElementProperty.Text("onDelete", ConstraintMessages.ConstraintPropertyOnDelete());

    /// <summary>The columns that <see cref="OnDelete"/> changes, when it does not change all of them.</summary>
    public static readonly ElementProperty<ImmutableArray<ElementId>> OnDeleteColumns =
        ElementProperty.ReferenceList("onDeleteColumns", ConstraintMessages.ConstraintPropertyOnDeleteColumns(), PropertyComparison.UnorderedSet);

    /// <summary>Whether PostgreSQL does not check it at all.</summary>
    public static readonly ElementProperty<bool> IsNotEnforced = ElementProperty.Flag("isNotEnforced", ConstraintMessages.ConstraintPropertyNotEnforced());

    /// <summary>Whether the rows that were there before it can break it. Only a database says it.</summary>
    public static readonly ElementProperty<bool> IsNotValidated = ElementProperty.Flag("isNotValidated", ConstraintMessages.ConstraintPropertyNotValidated());

    /// <summary>Whether the last column of a key is a range, or several, that must not overlap.</summary>
    public static readonly ElementProperty<bool> IsWithoutOverlaps = ElementProperty.Flag("isWithoutOverlaps", ConstraintMessages.ConstraintPropertyWithoutOverlaps());

    /// <summary>Whether the last column of a foreign key is a range that the ranges of the other table must cover.</summary>
    public static readonly ElementProperty<bool> IsPeriod = ElementProperty.Flag("isPeriod", ConstraintMessages.ConstraintPropertyPeriod());

    /// <summary>The table of a foreign key as it is written, then the columns, until they are resolved.</summary>
    internal static readonly ElementProperty<ImmutableArray<string>> WrittenReference =
        ElementProperty.TextList("writtenReference", ConstraintMessages.ConstraintPropertyReferences(), PropertyComparison.NotCompared);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => ConstraintMessages.ConstraintDisplayName();

    /// <inheritdoc />
    public ImmutableArray<string> ParentKinds => [TableKind.KindId];

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties =>
    [
        Type, Columns, Expression, IsNoInherit, IsNullsNotDistinct, IsDeferrable, IsInitiallyDeferred, References, ReferencedColumns, IsMatchFull,
        OnUpdate, OnDelete, OnDeleteColumns, IsNotEnforced, IsNotValidated, IsWithoutOverlaps, IsPeriod, WrittenReference, ScriptPlaces.Property,
        IndexDefinition.Method, IndexDefinition.Keys, IndexDefinition.Included, IndexDefinition.Predicate, IndexDefinition.Storage, IndexDefinition.Tablespace, IndexDefinition.IsReplicaIdentity,
    ];

    /// <inheritdoc />
    public string DocumentationPage => "objects/constraints.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<CommentStmt>(ObjectType.ObjectTabconstraint)];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } = [CatalogQuery.FromFile(typeof(ConstraintKind), "constraints.sql", (row, context) =>
    {
        if (context.Find(new(row.GetFieldValue<uint>(2), row.GetFieldValue<uint>(3))) is not { } table)
        {
            return;
        }

        if (row.GetBoolean(28))
        {
            // No script can say it yet, so nothing may drop it.
            var reference = $"CONSTRAINT {SqlIdentifier.Quote(row.GetString(4))} FOREIGN KEY ... REFERENCES {new QualifiedName(row.GetString(13), row.GetString(14)).ToSql()}";
            context.Diagnostics.Add(new(TableKind.UnreadClauses, null, TableMessages.PGDT0018(table.Id, reference)));
            return;
        }

        var constraint = context.DefineChild(table, IdOf(table.Id.Name, row.GetString(4)), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)));
        var type = row.GetString(5) switch { "p" => PrimaryKey, "u" => Unique, "c" => Check, "x" => Exclusion, _ => ForeignKey };
        var isEnforced = row.GetBoolean(22);
        constraint.Set(Type, type)
            .Set(Columns, type is Check or Exclusion ? [] : ColumnsOf(table.Id.Name, row.GetFieldValue<string[]>(6)))
            .Set(Expression, row.IsDBNull(7) ? null : row.GetString(7))

            // PostgreSQL says it of every key.
            .Set(IsNoInherit, type == Check && row.GetBoolean(8))
            .Set(IsDeferrable, row.GetBoolean(9))
            .Set(IsInitiallyDeferred, row.GetBoolean(10))
            .Set(IsNotValidated, isEnforced && !row.GetBoolean(11))
            .Set(IsNotEnforced, !isEnforced)
            .Set(IsNullsNotDistinct, row.GetBoolean(12))
            .Set(IsWithoutOverlaps, type != ForeignKey && row.GetBoolean(23))
            .Set(IsPeriod, type == ForeignKey && row.GetBoolean(23));
        if (HasIndex(constraint.Get(Type)))
        {
            constraint.Set(IndexDefinition.IsReplicaIdentity, row.GetBoolean(29))
                .Set(IndexDefinition.Included, ColumnsOf(table.Id.Name, row.GetFieldValue<string[]>(24)))
                .Set(IndexDefinition.Tablespace, row.IsDBNull(26) ? null : row.GetString(26));
            ReadIndex(constraint, table.Id.Name, row.GetString(25), row.GetFieldValue<string[]>(27));
        }

        if (type == ForeignKey)
        {
            var other = new QualifiedName(row.GetString(13), row.GetString(14));
            constraint.Set(References, TableKind.IdOf(other))
                .Set(ReferencedColumns, ColumnsOf(other, row.GetFieldValue<string[]>(15)))
                .Set(IsMatchFull, row.GetString(16) == "f")
                .Set(OnUpdate, ActionOf(row.GetString(17)))
                .Set(OnDelete, ActionOf(row.GetString(18)))
                .Set(OnDeleteColumns, ColumnsOf(table.Id.Name, row.GetFieldValue<string[]>(19)));
        }

        constraint.Comment = row.IsDBNull(20) ? null : row.GetString(20);
        if (row.GetFieldValue<string[]>(21) is { Length: > 0 } clauses)
        {
            context.Diagnostics.Add(new(TableKind.UnreadClauses, null, TableMessages.PGDT0018(constraint.Id, string.Join(", ", clauses))));
        }
    })];

    /// <summary>The id of a constraint.</summary>
    public static ElementId IdOf(QualifiedName table, string name)
    {
        ArgumentNullException.ThrowIfNull(table);
        return new(KindId, table.Append(name));
    }

    /// <summary>The index of a constraint has its name, among the tables of the schema.</summary>
    public IEnumerable<TakenName> GetOtherNames(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var name = element.Id.Name.Qualifier!.Qualifier!.Append(element.Id.Name.Name);
        yield return new(SchemaScope, name, IsExclusive: false);
        if (HasIndex(element.Get(Type)))
        {
            yield return new(TableKind.RelationScope, name);
        }
    }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var comment = (CommentStmt)statement.Statement;
        ImmutableArray<string> parts = [.. comment.Object.List.Items.Select(item => item.String.Sval)];
        context.Supplement(new(KindId, new(parts[^1]), Parent: new(TableKind.RelationScope, new(parts[..^1])) { Kind = TableKind.KindId }), statement.GetNameSpanAfter("CONSTRAINT"))
            .Comment = comment.Comment;
    }

    /// <summary>The names of PostgreSQL: <c>t_pkey</c>, <c>t_a_b_key</c>, <c>t_a_excl</c>, <c>t_a_check</c>, <c>t_a_fkey</c>.</summary>
    public QualifiedName GenerateName(Element element, Element? parent, NamingContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(context);
        var (table, schema) = (parent.Id.Name, parent.Id.Name.Qualifier!);
        var type = element.Get(Type);
        var (columns, label) = type switch
        {
            PrimaryKey => (null, "pkey"),
            Unique => (IndexColumnNames.Join(element.Get(Columns).Concat(element.Get(IndexDefinition.Included)).Select(column => column.Name.Name)), "key"),
            Exclusion => (IndexColumnNames.Join(element), "excl"),
            ForeignKey => (GeneratedName.Join(element.Get(Columns).Select(column => column.Name.Name)), "fkey"),
            _ => (OnlyColumn(element.Get(Expression)!, parent), "check"),
        };
        return table.Append(GeneratedName.Find(table.Name, columns, label, candidate =>
            context.IsUsed(SchemaScope, schema.Append(candidate)) || (HasIndex(type) && context.IsUsed(TableKind.RelationScope, schema.Append(candidate)))));
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        new ConstraintResolver(element, context).Resolve();
    }

    /// <summary>PostgreSQL adds casts to a condition.</summary>
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(context);
        if (ReferenceEquals(definition, IsNotValidated) && source.Get(IsNotValidated) && !context.IsTargetProject)
        {
            // The Target checked every row: it has all that the Source has, and a deployment creates it so. A project cannot say NOT VALID.
            return ComparisonResult.Equal;
        }

        if (!ReferenceEquals(definition, Expression) || source.Get(Expression) is not { } wanted || target.Get(Expression) is not { } current)
        {
            return IndexComparison.Compare(definition, source, target, context);
        }

        return ColumnKind.CompareExpressions(wanted, current, source, target, context);
    }

    /// <summary>A foreign key is created after all the tables.</summary>
    public bool IsCreatedWithParent(Element child)
    {
        ArgumentNullException.ThrowIfNull(child);
        return child.Get(Type) != ForeignKey;
    }

    /// <inheritdoc />
    public bool IsDefinedWithParent(Element child) => true;

    /// <summary>Two tables that reference each other cannot go before their foreign keys.</summary>
    public bool IsDroppedWithParent(Element child)
    {
        ArgumentNullException.ThrowIfNull(child);
        return child.Get(Type) != ForeignKey;
    }

    /// <inheritdoc />
    public IEnumerable<Operation> PlanCreatedWithParent(Element child, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(child);
        return [.. IndexPlan.SetReplicaIdentity(child), .. child.Comment is null ? [] : new[] { ConstraintPlan.Comment(child) }];
    }

    /// <inheritdoc />
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(before);
        IndexDefinition.RewriteNames(element, before.Id.Name.Qualifier!, names);
        element.Set(Expression, new SqlNames(names, before.Id.Name.Qualifier).InExpression(element.Get(Expression)));
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER TABLE {element.Id.Name.Qualifier!.ToSql()} RENAME CONSTRAINT {SqlIdentifier.Quote(element.Id.Name.Name)} TO {SqlIdentifier.Quote(newId.Name.Name)}", ConstraintMessages.PlanRenameConstraint(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        return new ConstraintPlan(difference, context).Operations();
    }

    /// <summary>Whether PostgreSQL makes an index for a type of constraint.</summary>
    internal static bool HasIndex(string? type) => type is PrimaryKey or Unique or Exclusion;

    /// <summary>The constraint as <c>CREATE TABLE</c> and <c>ADD</c> say it.</summary>
    internal static string Definition(Element constraint)
    {
        const string Tablespace = "USING INDEX TABLESPACE";
        var type = constraint.Get(Type);
        return string.Concat(
            $"CONSTRAINT {SqlIdentifier.Quote(constraint.Id.Name.Name)} ",
            type switch
            {
                PrimaryKey => $"PRIMARY KEY {Key(constraint.Get(Columns))}{IndexDefinition.IncludedToSql(constraint)}{IndexDefinition.OptionsToSql(constraint, Tablespace)}",
                Unique => $"UNIQUE {(constraint.Get(IsNullsNotDistinct) ? "NULLS NOT DISTINCT " : "")}{Key(constraint.Get(Columns))}{IndexDefinition.IncludedToSql(constraint)}{IndexDefinition.OptionsToSql(constraint, Tablespace)}",
                Exclusion => $"EXCLUDE USING {SqlIdentifier.Quote(constraint.Get(IndexDefinition.Method)!)} ({string.Join(", ", IndexDefinition.KeysOf(constraint).Select(key => key.ToSql()))})"
                    + IndexDefinition.IncludedToSql(constraint) + IndexDefinition.OptionsToSql(constraint, Tablespace)
                    + (constraint.Get(IndexDefinition.Predicate) is { } predicate ? $" WHERE ({predicate})" : ""),
                Check => $"CHECK ({constraint.Get(Expression)}){(constraint.Get(IsNoInherit) ? " NO INHERIT" : "")}",
                _ => $"FOREIGN KEY {Key(constraint.Get(Columns))} REFERENCES {constraint.Get(References)!.Name.ToSql()} {Key(constraint.Get(ReferencedColumns))}"
                    + (constraint.Get(IsMatchFull) ? " MATCH FULL" : "")
                    + (constraint.Get(OnUpdate) is { } update ? $" ON UPDATE {update.ToUpperInvariant()}" : "")
                    + (constraint.Get(OnDelete) is { } delete ? $" ON DELETE {delete.ToUpperInvariant()}" : "")
                    + (constraint.Get(OnDeleteColumns) is { IsEmpty: false } columns ? $" {List(columns)}" : ""),
            },
            constraint.Get(IsDeferrable) ? $" DEFERRABLE{(constraint.Get(IsInitiallyDeferred) ? " INITIALLY DEFERRED" : "")}" : "",
            constraint.Get(IsNotEnforced) ? " NOT ENFORCED" : "");

        string Key(ImmutableArray<ElementId> columns) => constraint.Get(IsWithoutOverlaps) ? $"{List(columns)[..^1]} WITHOUT OVERLAPS)"
            : constraint.Get(IsPeriod) ? $"({string.Join("", columns[..^1].Select(column => $"{SqlIdentifier.Quote(column.Name.Name)}, "))}PERIOD {SqlIdentifier.Quote(columns[^1].Name.Name)})"
            : List(columns);

        static string List(ImmutableArray<ElementId> columns) => $"({string.Join(", ", columns.Select(column => SqlIdentifier.Quote(column.Name.Name)))})";
    }

    internal static ImmutableArray<ElementId> ColumnsOf(QualifiedName table, IEnumerable<string> names) => [.. names.Select(name => ColumnKind.IdOf(table, name))];

    /// <summary>Reads the index of a constraint from its definition in the database.</summary>
    private static void ReadIndex(ElementBuilder constraint, QualifiedName table, string definition, string[] storage)
    {
        var method = IndexMethod.Default;
        if (constraint.Get(Type) == Exclusion && PostgresSqlParser.Instance.ParseScript(SourceText.From($"CREATE TABLE t (CONSTRAINT c {definition})")).Statements is
            [{ Statement: CreateStmt { TableElts: [{ Constraint: { } exclusion }] } }])
        {
            method = exclusion.AccessMethod;
            constraint.Set(IndexDefinition.Method, method)
                .Set(IndexDefinition.Keys, [.. ConstraintBinder.ExclusionKeys(table, exclusion).Select(key => IndexResolver.WithSchemas(key).ToValue())])
                .Set(IndexDefinition.Predicate, exclusion.WhereClause?.Unwrap() is { } where ? PostgresSqlParser.Instance.Deparse(where) : null);
        }

        // name=value
        var parameters = StorageParameters.None.AddRange(storage.Select(item => item.Split('=', 2)).Select(item => KeyValuePair.Create(item[0], item[^1])));
        constraint.Set(IndexDefinition.Storage, StorageParameters.ToValue(StorageParameters.Normalize(method, parameters)).Entries);
    }

    /// <summary>What a letter of the parser and of <c>pg_constraint</c> means.</summary>
    internal static string? ActionOf(string letter) => letter switch
    {
        "r" => "restrict",
        "c" => "cascade",
        "n" => "set null",
        "d" => "set default",
        _ => null,
    };

    /// <summary>The column of a condition that uses only one, which PostgreSQL puts in the name.</summary>
    private static string? OnlyColumn(string expression, Element table)
    {
        var columns = SqlTree.Parse(expression)?.Columns().Select(name => name.Name).Distinct(StringComparer.Ordinal).Take(2).ToList() ?? [];
        return columns is [var only] && table.Children.Any(child => child.Id.Equals(ColumnKind.IdOf(table.Id.Name, only))) ? only : null;
    }
}
