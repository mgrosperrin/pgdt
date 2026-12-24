using System.Collections.Immutable;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Constraints;

/// <summary>A constraint of a table: a primary key, a unique constraint, a check or a foreign key.</summary>
/// <remarks><c>NOT NULL</c> is a property of the column, although PostgreSQL 18 makes it a constraint.</remarks>
public sealed class ConstraintKind : IStatementBinder, INameGenerator, IReferenceResolver, ICatalogReader, IPropertyComparer, IElementPlanner
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "constraint";

    /// <summary>The values of <see cref="Type"/>.</summary>
    public const string PrimaryKey = "primary key", Unique = "unique", Check = "check", ForeignKey = "foreign key";

    /// <summary>The names of the constraints of a schema. Two tables can use the same one, but PostgreSQL never generates a name that is there.</summary>
    internal const string SchemaScope = "constraint-in-schema";

    /// <summary>What it is.</summary>
    public static readonly ElementProperty<string?> Type = ElementProperty.Text("type", ConstraintMessages.ConstraintPropertyType());

    /// <summary>The columns of a key, in order. Empty for a check.</summary>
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
        OnUpdate, OnDelete, OnDeleteColumns, IsNotEnforced, IsNotValidated, WrittenReference,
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

        if (row.GetBoolean(23))
        {
            // No script can say it yet, so nothing may drop it.
            var reference = $"CONSTRAINT {SqlIdentifier.Quote(row.GetString(4))} FOREIGN KEY ... REFERENCES {new QualifiedName(row.GetString(13), row.GetString(14)).ToSql()}";
            context.Diagnostics.Add(new(TableKind.UnreadClauses, null, TableMessages.PGDT0018(table.Id, reference)));
            return;
        }

        var constraint = context.DefineChild(table, IdOf(table.Id.Name, row.GetString(4)), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)));
        var type = row.GetString(5) switch { "p" => PrimaryKey, "u" => Unique, "c" => Check, _ => ForeignKey };
        var isEnforced = row.GetBoolean(22);
        constraint.Set(Type, type)
            .Set(Columns, type == Check ? [] : ColumnsOf(table.Id.Name, row.GetFieldValue<string[]>(6)))
            .Set(Expression, row.IsDBNull(7) ? null : row.GetString(7))

            // PostgreSQL says it of every key.
            .Set(IsNoInherit, type == Check && row.GetBoolean(8))
            .Set(IsDeferrable, row.GetBoolean(9))
            .Set(IsInitiallyDeferred, row.GetBoolean(10))
            .Set(IsNotValidated, isEnforced && !row.GetBoolean(11))
            .Set(IsNotEnforced, !isEnforced)
            .Set(IsNullsNotDistinct, row.GetBoolean(12));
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

    /// <summary>The index of a primary key or of a unique constraint has its name, among the tables of the schema.</summary>
    public IEnumerable<TakenName> GetOtherNames(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var name = element.Id.Name.Qualifier!.Qualifier!.Append(element.Id.Name.Name);
        yield return new(SchemaScope, name, IsExclusive: false);
        if (element.Get(Type) is PrimaryKey or Unique)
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
        context.Supplement(new(KindId, new(parts[^1]), Parent: new(TableKind.RelationScope, new(parts[..^1]))), statement.GetNameSpanAfter("CONSTRAINT"))
            .Comment = comment.Comment;
    }

    /// <summary>The names of PostgreSQL: <c>t_pkey</c>, <c>t_a_b_key</c>, <c>t_a_check</c>, <c>t_a_fkey</c>.</summary>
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
            Unique => (GeneratedName.Join(element.Get(Columns).Select(column => column.Name.Name)), "key"),
            ForeignKey => (GeneratedName.Join(element.Get(Columns).Select(column => column.Name.Name)), "fkey"),
            _ => (OnlyColumn(element.Get(Expression)!, parent), "check"),
        };
        return table.Append(GeneratedName.Find(table.Name, columns, label, candidate =>
            context.IsUsed(SchemaScope, schema.Append(candidate)) || (type is PrimaryKey or Unique && context.IsUsed(TableKind.RelationScope, schema.Append(candidate)))));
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
        if (!ReferenceEquals(definition, Expression) || source.Get(Expression) is not { } wanted || target.Get(Expression) is not { } current)
        {
            return null;
        }

        var result = ExpressionNormalizer.Compare(wanted, current, ColumnKind.TypesFor(source, target, context));

        // PostgreSQL reads the condition again when the type of a column changes: it can refuse it, or keep casts for the
        // type that the column had. It reads all the rows anyway.
        return result != ComparisonResult.Different && UsesChangedType(wanted, source, target, context) ? ComparisonResult.Different : result;
    }

    private static bool UsesChangedType(string expression, Element source, Element target, ComparisonContext context)
    {
        if (context.Source.ParentOf(source.Id) is not { } table || context.Target.ParentOf(target.Id) is not { } previous)
        {
            return false;
        }

        // The length counts for nothing in the casts.
        var types = previous.Children.Where(child => child.Id.Kind == ColumnKind.KindId).ToDictionary(column => context.ToSource(column.Id), TypeOf);
        return SqlTree.Parse(expression)?.Columns().Select(column => table.Children.FirstOrDefault(child => child.Id.Equals(ColumnKind.IdOf(table.Id.Name, column.Name)))).OfType<Element>()
            .Any(column => types.TryGetValue(column.Id, out var type) && type != TypeOf(column)) == true;

        static string TypeOf(Element column)
        {
            var type = TypeNameNormalizer.Normalize(column.Get(ColumnKind.Type)!);
            var (start, end) = (type.IndexOf('(', StringComparison.Ordinal), type.IndexOf(')', StringComparison.Ordinal));
            return start < 0 ? type : type.Remove(start, end - start + 1);
        }
    }

    /// <summary>A foreign key is created after all the tables.</summary>
    public bool IsCreatedWithParent(Element child)
    {
        ArgumentNullException.ThrowIfNull(child);
        return child.Get(Type) != ForeignKey;
    }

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
        return child.Comment is null ? [] : [ConstraintPlan.Comment(child)];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        return new ConstraintPlan(difference, context).Operations();
    }

    /// <summary>The constraint as <c>CREATE TABLE</c> and <c>ADD</c> say it.</summary>
    internal static string Definition(Element constraint)
    {
        var type = constraint.Get(Type);
        return string.Concat(
            $"CONSTRAINT {SqlIdentifier.Quote(constraint.Id.Name.Name)} ",
            type switch
            {
                PrimaryKey => $"PRIMARY KEY {List(constraint.Get(Columns))}",
                Unique => $"UNIQUE {(constraint.Get(IsNullsNotDistinct) ? "NULLS NOT DISTINCT " : "")}{List(constraint.Get(Columns))}",
                Check => $"CHECK ({constraint.Get(Expression)}){(constraint.Get(IsNoInherit) ? " NO INHERIT" : "")}",
                _ => $"FOREIGN KEY {List(constraint.Get(Columns))} REFERENCES {constraint.Get(References)!.Name.ToSql()} {List(constraint.Get(ReferencedColumns))}"
                    + (constraint.Get(IsMatchFull) ? " MATCH FULL" : "")
                    + (constraint.Get(OnUpdate) is { } update ? $" ON UPDATE {update.ToUpperInvariant()}" : "")
                    + (constraint.Get(OnDelete) is { } delete ? $" ON DELETE {delete.ToUpperInvariant()}" : "")
                    + (constraint.Get(OnDeleteColumns) is { IsEmpty: false } columns ? $" {List(columns)}" : ""),
            },
            constraint.Get(IsDeferrable) ? $" DEFERRABLE{(constraint.Get(IsInitiallyDeferred) ? " INITIALLY DEFERRED" : "")}" : "",
            constraint.Get(IsNotEnforced) ? " NOT ENFORCED" : "");

        static string List(ImmutableArray<ElementId> columns) => $"({string.Join(", ", columns.Select(column => SqlIdentifier.Quote(column.Name.Name)))})";
    }

    internal static ImmutableArray<ElementId> ColumnsOf(QualifiedName table, IEnumerable<string> names) => [.. names.Select(name => ColumnKind.IdOf(table, name))];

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
