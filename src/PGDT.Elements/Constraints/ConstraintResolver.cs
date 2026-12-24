using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Tables;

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

    private readonly Element _table = context.Parent!;

    /// <summary>Does the work.</summary>
    public void Resolve()
    {
        CheckOtherKeys();

        // PostgreSQL drops the constraint with the column.
        CheckColumns(constraint.Get(ConstraintKind.Columns), _table.Id, DependencyKind.Automatic);
        if (constraint.Get(ConstraintKind.Expression) is { } expression)
        {
            constraint.Set(ConstraintKind.Expression, new ExpressionResolver(constraint, _table.Id, context).Resolve(expression));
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

        var before = _table.Children
            .Where(child => child.Id.Kind == ConstraintKind.KindId && child.Get(ConstraintKind.Type) is ConstraintKind.PrimaryKey or ConstraintKind.Unique)
            .OrderBy(child => child.Origin?.Span.Start).ThenBy(child => child.Id).TakeWhile(child => !child.Id.Equals(constraint.Id)).ToList();
        if (constraint.Get(ConstraintKind.Type) == ConstraintKind.PrimaryKey && before.Exists(key => key.Get(ConstraintKind.Type) == ConstraintKind.PrimaryKey))
        {
            Report(ConstraintBinder.SecondPrimaryKey, ConstraintMessages.PGDT1028(_table.Id));
        }
        else if (before.Exists(key => key.Get(ConstraintKind.Columns).SequenceEqual(constraint.Get(ConstraintKind.Columns))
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
        var keys = context.Symbols.Find(other)!.Children.Where(child => child.Get(ConstraintKind.Type) is ConstraintKind.PrimaryKey or ConstraintKind.Unique && child.Id.Kind == ConstraintKind.KindId)
            .OrderBy(child => child.Get(ConstraintKind.Type) == ConstraintKind.PrimaryKey ? 0 : 1).ToList();
        var columns = ConstraintKind.ColumnsOf(other.Name, written);
        Element? key;
        if (columns.IsEmpty)
        {
            key = keys.Find(item => item.Get(ConstraintKind.Type) == ConstraintKind.PrimaryKey);
            columns = key?.Get(ConstraintKind.Columns) ?? [];
        }
        else if (CheckColumns(columns, other, DependencyKind.Normal))
        {
            // In any order, and never one that a transaction can break for a while.
            key = keys.Find(item => !item.Get(ConstraintKind.IsDeferrable) && item.Get(ConstraintKind.Columns) is var found
                && found.Length == columns.Length && found.ToHashSet().SetEquals(columns));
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
        else if (key is null || key.Get(ConstraintKind.IsDeferrable))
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
        }
    }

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
