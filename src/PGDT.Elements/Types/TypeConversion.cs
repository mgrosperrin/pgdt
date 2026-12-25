using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Tables;

namespace PGDT.Elements.Types;

/// <summary>What is lost when the values of a column go from the old version of a type to the new one, through their text.</summary>
internal static class TypeConversion
{
    private const int MaximumDepth = 100;

    /// <summary>
    /// A condition on a column that tells whether some values have no place in the new type, or <see langword="null"/>
    /// when all of them have one.
    /// </summary>
    public static string? LossOf(Element column, string type, PlanningContext context)
    {
        var name = SqlIdentifier.Quote(column.Id.Name.Name);
        var (written, isArray) = TypeNames.NameOf(type);
        if (TypeNames.Find(context.Target, written) is { } current && current.Id.Kind == EnumKind.KindId && FindWanted(current, context) is { } wanted && wanted.Id.Kind == EnumKind.KindId)
        {
            var removed = current.Get(EnumKind.Labels).Except(wanted.Get(EnumKind.Labels)).Select(label => SqlLiteral.Quote(label)).ToList();
            return removed.Count == 0 ? null
                : isArray ? ColumnPlan.HasValue(column, $"::pg_catalog.text[] OPERATOR(pg_catalog.&&) ARRAY[{string.Join(", ", removed)}]::pg_catalog.text[]")
                : ColumnPlan.HasValue(column, $"::pg_catalog.text IN ({string.Join(", ", removed)})");
        }

        return IsSafe(type, type, context, 0) ? null : ColumnPlan.HasValue(column, "IS DISTINCT FROM NULL");
    }

    private static bool IsSafe(string from, string to, PlanningContext context, int depth)
    {
        var (name, isArray) = TypeNames.NameOf(from);
        var (newName, isNewArray) = TypeNames.NameOf(to);
        var (current, wanted) = (TypeNames.Find(context.Target, name), TypeNames.Find(context.Source, newName));
        if (depth >= MaximumDepth || isArray != isNewArray)
        {
            return false;
        }

        if (current?.Id.Kind == DomainKind.KindId || wanted?.Id.Kind == DomainKind.KindId)
        {
            // PostgreSQL stops when a value breaks a condition: nothing is lost.
            return IsSafe(Under(from, current, isArray), Under(to, wanted, isArray), context, depth + 1);
        }

        return (current?.Id.Kind, wanted?.Id.Kind) switch
        {
            (null, null) => ColumnPlan.IsWider(from, to),
            (EnumKind.KindId, EnumKind.KindId) => !current!.Get(EnumKind.Labels).Except(wanted!.Get(EnumKind.Labels)).Any(),
            (RangeTypeKind.KindId, RangeTypeKind.KindId) => IsSafe(current!.Get(RangeTypeKind.Subtype)!, wanted!.Get(RangeTypeKind.Subtype)!, context, depth + 1),

            // The conversion keeps an attribute that goes: the operation that drops it has its own condition.
            (CompositeTypeKind.KindId, CompositeTypeKind.KindId) => (name!.Equals(newName) || HaveSamePlaces(current!, wanted!, context)) && AttributeKind.Of(current!).All(old =>
                AttributeKind.Of(wanted!).FirstOrDefault(attribute => attribute.Id.Name.Name == old.Id.Name.Name) is not { } attribute
                || IsSafe(old.Get(AttributeKind.Type)!, attribute.Get(AttributeKind.Type)!, context, depth + 1)),
            _ => false,
        };

        static string Under(string type, Element? domain, bool isArray) => domain?.Id.Kind != DomainKind.KindId ? type : domain.Get(DomainKind.Type) + (isArray && !TypeNames.NameOf(domain.Get(DomainKind.Type)!).IsArray ? "[]" : "");
    }

    /// <summary>
    /// Whether the text of a row of one type is right for another one. The two versions of one type always have the same
    /// places while the values go from one to the other (<see cref="CompositeTypeKind.SetAside"/>).
    /// </summary>
    private static bool HaveSamePlaces(Element current, Element wanted, PlanningContext context)
    {
        return Names(current).SequenceEqual(Names(wanted), StringComparer.Ordinal)
            && (context.Target.Find(wanted.Id) is not { } existing || Names(current).SequenceEqual(Names(existing), StringComparer.Ordinal));

        static IEnumerable<string> Names(Element type) => AttributeKind.Of(type).Select(attribute => attribute.Id.Name.Name);
    }

    private static Element? FindWanted(Element current, PlanningContext context) => context.Source.Find(context.ToSource(current.Id));
}
