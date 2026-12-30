using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Comparison.Normalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Indexes;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;

namespace PGDT.Elements.Constraints;

/// <summary>Finds the columns and the table that a constraint uses.</summary>
internal sealed class ConstraintResolver(ElementBuilder constraint, ResolutionContext context)
{
    /// <summary>PGDT2018: a foreign key to something that is not a table.</summary>
    public static readonly DiagnosticDescriptor NotTable = new("PGDT2018", DiagnosticSeverity.Error);

    /// <summary>PGDT2019: a foreign key to columns that no key guarantees.</summary>
    public static readonly DiagnosticDescriptor NoKey = new("PGDT2019", DiagnosticSeverity.Error);

    /// <summary>PGDT2020: a foreign key that does not have as many columns as what it references.</summary>
    public static readonly DiagnosticDescriptor WrongCount = new("PGDT2020", DiagnosticSeverity.Error);

    /// <summary>PGDT2022: a foreign key between types that PostgreSQL cannot compare.</summary>
    public static readonly DiagnosticDescriptor IncompatibleTypes = new("PGDT2022", DiagnosticSeverity.Error);

    /// <summary>PGDT2023: an action that would have to change a generated column.</summary>
    public static readonly DiagnosticDescriptor ActionOnGenerated = new("PGDT2023", DiagnosticSeverity.Error);

    // cidr is compared as inet, character varying as text, and regclass as oid.
    private static readonly List<QualifiedName> IndexTypes = [new(CatalogPack.SystemSchema, "text"), new(CatalogPack.SystemSchema, "inet"), new(CatalogPack.SystemSchema, "oid")];

    private readonly ProjectCatalog _catalog = new(constraint, context);
    private readonly Element _table = context.Parent!;

    /// <summary>Does the work.</summary>
    public void Resolve()
    {
        CheckOtherKeys();

        // PostgreSQL drops the constraint with the column.
        CheckColumns(constraint.Get(ConstraintKind.Columns), _table.Id, DependencyKind.Automatic);
        if (constraint.Get(ConstraintKind.Expression) is { } expression)
        {
            constraint.Set(ConstraintKind.Expression, new ExpressionResolver(constraint, _table.Id, context)
                .Resolve(expression, ScriptPlaces.Take(constraint).Of(ConstraintKind.Expression.Name, () => SqlTree.ParseNode(expression))));
        }

        if (ConstraintKind.HasIndex(constraint.Get(ConstraintKind.Type)))
        {
            new IndexResolver(constraint, context).Resolve();
        }

        if (constraint.Get(ConstraintKind.WrittenReference) is [var written, .. var columns])
        {
            constraint.Set(ConstraintKind.WrittenReference, []);
            ResolveReference(QualifiedName.Parse(written), columns);
        }
    }

    /// <summary>Compares a key with those before it, which can come from <c>LIKE</c>.</summary>
    private void CheckOtherKeys()
    {
        if (constraint.Get(ConstraintKind.Type) is not (ConstraintKind.PrimaryKey or ConstraintKind.Unique))
        {
            return;
        }

        // PostgreSQL only looks for the same key twice inside a statement, and makes those that LIKE copies on their own.
        var isCopy = _table.Origin is not null && _table.Origin.Equals(constraint.Origin);
        var before = _table.Children
            .Where(child => child.Id.Kind == ConstraintKind.KindId && child.Get(ConstraintKind.Type) is ConstraintKind.PrimaryKey or ConstraintKind.Unique)
            .OrderBy(child => child.Origin?.Span.Start).ThenBy(child => child.Id).TakeWhile(child => !child.Id.Equals(constraint.Id)).ToList();
        if (constraint.Get(ConstraintKind.Type) == ConstraintKind.PrimaryKey && before.Exists(key => key.Get(ConstraintKind.Type) == ConstraintKind.PrimaryKey))
        {
            Report(ConstraintBinder.SecondPrimaryKey, ConstraintMessages.PGDT1028(_table.Id));
        }
        else if (!isCopy && before.Exists(key => !(_table.Origin is not null && _table.Origin.Equals(key.Origin)) && key.Get(ConstraintKind.Columns).SequenceEqual(constraint.Get(ConstraintKind.Columns))
            && Names(key.Get(IndexDefinition.Included)).SequenceEqual(Names(constraint.Get(IndexDefinition.Included)), StringComparer.Ordinal)
            && key.Get(ConstraintKind.IsWithoutOverlaps) == constraint.Get(ConstraintKind.IsWithoutOverlaps)
            && key.Get(ConstraintKind.IsDeferrable) == constraint.Get(ConstraintKind.IsDeferrable)
            && key.Get(ConstraintKind.IsInitiallyDeferred) == constraint.Get(ConstraintKind.IsInitiallyDeferred)
            && key.Get(ConstraintKind.IsNullsNotDistinct) == constraint.Get(ConstraintKind.IsNullsNotDistinct)))
        {
            Report(ConstraintBinder.RedundantKey, ConstraintMessages.PGDT1031(string.Join(", ", constraint.Get(ConstraintKind.Columns).Select(column => column.Name.Name))));
        }
    }

    private void ResolveReference(QualifiedName name, ImmutableArray<string> written)
    {
        if (context.Find(name, TableKind.RelationScope) is not [var other, ..])
        {
            Report(ExpressionResolver.UnknownRelation, ExpressionMessages.PGDT2014(name));
            return;
        }

        if (other.Kind != TableKind.KindId)
        {
            Report(NotTable, ConstraintMessages.PGDT2018(name));
            return;
        }

        constraint.Set(ConstraintKind.References, other);
        context.AddDependency(constraint.Id, other, isBreakable: true, location: constraint.Origin);
        var isPeriod = constraint.Get(ConstraintKind.IsPeriod);
        var table = context.Symbols.Find(other)!;

        // A partition also has the keys of its table.
        var keys = table.Children.Concat(TableInheritance.IndexesOf(table, context.Symbols.Find)).Where(IsKey)
            .OrderBy(child => child.Get(ConstraintKind.Type) switch { ConstraintKind.PrimaryKey => 0, ConstraintKind.Unique => 1, _ => 2 }).ToList();
        var columns = ConstraintKind.ColumnsOf(other.Name, written);
        Element? key;
        if (columns.IsEmpty)
        {
            key = keys.Find(item => item.Get(ConstraintKind.Type) == ConstraintKind.PrimaryKey);
            columns = key is null ? [] : ColumnsOf(key, other);
        }
        else if (CheckColumns(columns, other, DependencyKind.Normal))
        {
            // In any order, and never one that a transaction can break for a while. A period is always the last one.
            key = keys.Find(item => !item.Get(ConstraintKind.IsDeferrable) && item.Get(ConstraintKind.IsWithoutOverlaps) == isPeriod && ColumnsOf(item, other) is var found
                && found.Length == columns.Length && found.ToHashSet().SetEquals(columns) && (!isPeriod || found[^1].Equals(columns[^1])));
        }
        else
        {
            return;
        }

        var count = constraint.Get(ConstraintKind.Columns).Length;
        if (!columns.IsEmpty && columns.Length != count)
        {
            Report(WrongCount, ConstraintMessages.PGDT2020(count, columns.Length, other));
        }
        else if (key is null || key.Get(ConstraintKind.IsDeferrable) || key.Get(ConstraintKind.IsWithoutOverlaps) != isPeriod)
        {
            Report(NoKey, ConstraintMessages.PGDT2019(other, written.IsEmpty ? "PRIMARY KEY" : string.Join(", ", written)));
        }
        else
        {
            constraint.Set(ConstraintKind.ReferencedColumns, columns);
            context.AddDependency(constraint.Id, key.Id, isBreakable: true, location: constraint.Origin);
            if (written.IsEmpty)
            {
                CheckColumns(columns, other, DependencyKind.Normal);
            }

            CheckTypes(columns);
            CheckActions();
        }
    }

    private void CheckTypes(ImmutableArray<ElementId> others)
    {
        foreach (var (column, other) in constraint.Get(ConstraintKind.Columns).Zip(others))
        {
            if (TypeOf(column) is { } type && TypeOf(other) is { } referenced && !CanCompare(referenced, type))
            {
                Report(IncompatibleTypes, ConstraintMessages.PGDT2022(column, SqlTypeNames.ToDisplay(type), other, SqlTypeNames.ToDisplay(referenced)));
            }
        }

        // The columns of the other table can still have the names of the script.
        QualifiedName? TypeOf(ElementId id) => context.Symbols.Find(id)?.Get(ColumnKind.Type) is { } type
            && _catalog.ResolveType(ExpressionResolver.TypeNameOf(type), context.Options.SearchPath) is { IsFound: true } answer ? answer.Items[0].Name : null;
    }

    /// <summary>Whether the values of a column can be looked for in a key: with an operator, or after a conversion.</summary>
    private bool CanCompare(QualifiedName key, QualifiedName column) =>
        key.Equals(column)
        || key.Parts[0] != CatalogPack.SystemSchema || column.Parts[0] != CatalogPack.SystemSchema
        || (KeyTypeOf(key) is var type && !type.Equals(key) ? CanCompare(type, column) : HasOperator(key, column));

    private bool HasOperator(QualifiedName key, QualifiedName column) =>
        _catalog.FindOperators(new(CatalogPack.SystemSchema, "=")).Items.Any(item => key.Equals(item.Left) && column.Equals(item.Right))
        || _catalog.FindCasts(column, key).Items.Any(cast => cast.Context == CatalogCastContext.Implicit);

    /// <summary>The type that an index compares: some types have no operators of their own.</summary>
    private QualifiedName KeyTypeOf(QualifiedName type) => _catalog.FindDefaultOperatorClass("btree", type).IsFound ? type
        : IndexTypes.Find(item => _catalog.FindCasts(type, item).Items.Any(cast => cast.Context == CatalogCastContext.Implicit)) ?? type;

    private void CheckActions()
    {
        var (onUpdate, onDelete) = (constraint.Get(ConstraintKind.OnUpdate), constraint.Get(ConstraintKind.OnDelete));
        var action = onUpdate is "cascade" or "set null" or "set default" ? $"ON UPDATE {onUpdate}" : onDelete is "set null" or "set default" ? $"ON DELETE {onDelete}" : null;
        if (action is not null && constraint.Get(ConstraintKind.Columns).Select(context.Symbols.Find).FirstOrDefault(column => column?.Get(ColumnKind.Generated) is not null) is { } generated)
        {
            Report(ActionOnGenerated, ConstraintMessages.PGDT2023(action.ToUpperInvariant(), generated.Id));
        }
    }

    /// <summary>Whether a foreign key can use something. An index is enough for PostgreSQL, if it has all the rows and only columns.</summary>
    private static bool IsKey(Element child) => child.Id.Kind switch
    {
        ConstraintKind.KindId => child.Get(ConstraintKind.Type) is ConstraintKind.PrimaryKey or ConstraintKind.Unique,
        IndexKind.KindId => child.Get(IndexKind.IsUnique) && child.Get(IndexDefinition.Predicate) is null && IndexDefinition.KeysOf(child).All(key => key.Column is not null),
        _ => false,
    };

    private static ImmutableArray<ElementId> ColumnsOf(Element key, ElementId table) => key.Id.Kind == IndexKind.KindId
        ? ConstraintKind.ColumnsOf(table.Name, IndexDefinition.KeysOf(key).Select(item => item.Column!.Name.Name))
        : TableInheritance.Translate(key.Get(ConstraintKind.Columns), table);

    private static IEnumerable<string> Names(ImmutableArray<ElementId> columns) => columns.Select(column => column.Name.Name);

    /// <summary>Records the columns, and reports those that do not exist.</summary>
    /// <returns>Whether all of them exist.</returns>
    private bool CheckColumns(ImmutableArray<ElementId> columns, ElementId table, DependencyKind kind)
    {
        var areFound = true;
        foreach (var column in columns.Distinct())
        {
            if (context.Symbols.Find(column) is null)
            {
                Report(ExpressionResolver.UnknownColumn, ExpressionMessages.PGDT2012(column.Name.Name, table));
                areFound = false;
            }
            else
            {
                context.AddDependency(constraint.Id, column, kind, isBreakable: !table.Equals(_table.Id), location: constraint.Origin);
            }
        }

        return areFound;
    }

    private void Report(DiagnosticDescriptor descriptor, Core.Messages.Message message) => context.Diagnostics.Add(new(descriptor, constraint.Origin, message));
}
