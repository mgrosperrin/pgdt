using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;

namespace PGDT.Elements.Tables;

/// <summary>
/// The names of the constraints that refuse NULL, since PostgreSQL 18. They are among those of the other constraints of
/// the table, and several columns can exchange theirs: a name that something else wants is given up before anything else.
/// </summary>
internal static class NotNullNames
{
    /// <summary>The name that PostgreSQL gives.</summary>
    public static string Usual(ElementId column) => GeneratedName.Make(column.Name.Qualifier!.Name, column.Name.Name, "not_null");

    /// <summary>Also when another constraint of the schema had the name, which adds a number.</summary>
    public static bool IsUsual(ElementId column, string name)
    {
        var label = "not_null" + name[name.AsSpan().TrimEnd("0123456789").Length..];
        return name == GeneratedName.Make(column.Name.Qualifier!.Name, column.Name.Name, label);
    }

    /// <summary>The name that the constraint of a column has when the statements of the main phase start.</summary>
    /// <param name="column">A column of the Target.</param>
    /// <param name="context">What the plan can see.</param>
    public static string After(Element column, PlanningContext context) =>
        Of(column) is { } name && WantedNames(context.ToSource(column.Id).Name.Qualifier!, except: context.ToSource(column.Id), context).Contains(name)
            ? NewName(column, context)
            : Of(column) ?? Usual(column.Id);

    /// <summary>Takes a name from the column that has it, for something else.</summary>
    /// <param name="id">What needs the name, in the Source.</param>
    /// <param name="name">The name.</param>
    /// <param name="context">What the plan can see.</param>
    public static IEnumerable<Operation> Release(ElementId id, string name, PlanningContext context)
    {
        var table = context.PostgresVersion < 18 ? null : FindTable(id.Name.Qualifier!, context);
        var holder = table?.Children.FirstOrDefault(child => child.Id.Kind == ColumnKind.KindId && Of(child) == name && !context.ToSource(child.Id).Equals(id));
        if (holder is not null)
        {
            // Nothing has its new name yet in the phase Early.
            yield return new(
                id, OperationKind.Alter, $"ALTER TABLE {table!.Id.Name.ToSql()} RENAME CONSTRAINT {SqlIdentifier.Quote(name)} TO {SqlIdentifier.Quote(NewName(holder, context))}",
                TableMessages.PlanRenameNotNull(context.ToSource(holder.Id)))
            { Phase = OperationPhase.Early };
        }
    }

    private static string? Of(Element column) => !column.Get(ColumnKind.IsNotNull) ? null : column.Get(ColumnKind.NotNullName) ?? column.Get(ColumnKind.NumberedNotNullName) ?? Usual(column.Id);

    /// <summary>One that PostgreSQL could have given, so that it can stay.</summary>
    private static string NewName(Element column, PlanningContext context)
    {
        var wanted = WantedNames(context.ToSource(column.Id).Name.Qualifier!, except: null, context);
        var table = context.Target.ParentOf(column.Id)!;
        var used = table.Children.Select(child => child.Id.Kind == ColumnKind.KindId ? Of(child) : child.Id.Name.Name).ToHashSet(StringComparer.Ordinal);

        // Names that are too long can become the same one once they are shorter, so each column leaves its name to those before.
        foreach (var other in table.Children.Where(child => child.Id.Kind == ColumnKind.KindId && Of(child) is not null))
        {
            var name = GeneratedName.Find(table.Id.Name.Name, other.Id.Name.Name, "not_null", candidate => wanted.Contains(candidate) || used.Contains(candidate));
            if (other.Id.Equals(column.Id))
            {
                return name;
            }

            used.Add(name);
        }

        throw new ArgumentException($"{column.Id} has no constraint that refuses NULL.", nameof(column));
    }

    private static ImmutableHashSet<string> WantedNames(QualifiedName table, ElementId? except, PlanningContext context) =>
    [
        .. (context.Source.Find(TableKind.IdOf(table))?.Children ?? []).Where(child => !child.Id.Equals(except))
            .Select(child => child.Id.Kind switch { ConstraintKind.KindId => child.Id.Name.Name, ColumnKind.KindId => child.Get(ColumnKind.NotNullName), _ => null }).OfType<string>(),
    ];

    private static Element? FindTable(QualifiedName name, PlanningContext context) =>
        context.Target.Elements.FirstOrDefault(element => element.Id.Kind == TableKind.KindId && context.ToSource(element.Id).Name.Equals(name));
}
