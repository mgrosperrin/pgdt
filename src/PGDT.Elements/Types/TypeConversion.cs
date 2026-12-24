using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Tables;

namespace PGDT.Elements.Types;

/// <summary>How the values of a column go from the old version of a type to the new one.</summary>
internal static class TypeConversion
{
    private const int MaximumDepth = 100;

    /// <summary>The expression that converts a value.</summary>
    /// <param name="value">The value, of the old type.</param>
    /// <param name="type">The name of the type, which both versions have, with <c>[]</c> for an array.</param>
    /// <param name="context">The deployment.</param>
    public static string Convert(string value, string type, PlanningContext context) => Convert(value, type, type, context, 0);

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

    private static string Convert(string value, string from, string to, PlanningContext context, int depth)
    {
        var (name, isArray) = TypeNames.NameOf(from);
        if (depth < MaximumDepth && !isArray && TypeNames.Find(context.Target, name) is { } current && current.Id.Kind == CompositeTypeKind.KindId
            && TypeNames.Find(context.Source, TypeNames.NameOf(to).Name) is { } wanted && wanted.Id.Kind == CompositeTypeKind.KindId && !HaveSameAttributes(current, wanted))
        {
            // By name, because the text of a row only has places.
            var attributes = AttributeKind.Of(current).ToDictionary(attribute => attribute.Id.Name.Name, StringComparer.Ordinal);
            var values = AttributeKind.Of(wanted).Select(attribute => attributes.TryGetValue(attribute.Id.Name.Name, out var old)
                ? Convert($"({value}).{SqlIdentifier.Quote(attribute.Id.Name.Name)}", old.Get(AttributeKind.Type)!, attribute.Get(AttributeKind.Type)!, context, depth + 1) : "NULL");
            return $"CASE WHEN {value} IS DISTINCT FROM NULL THEN ROW({string.Join(", ", values)})::{to} END";
        }

        return $"{value}::text::{to}";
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
            (CompositeTypeKind.KindId, CompositeTypeKind.KindId) => AttributeKind.Of(current!).All(old =>
                AttributeKind.Of(wanted!).FirstOrDefault(attribute => attribute.Id.Name.Name == old.Id.Name.Name) is { } attribute
                && IsSafe(old.Get(AttributeKind.Type)!, attribute.Get(AttributeKind.Type)!, context, depth + 1)),
            _ => false,
        };

        static string Under(string type, Element? domain, bool isArray) => domain?.Id.Kind != DomainKind.KindId ? type : domain.Get(DomainKind.Type) + (isArray && !TypeNames.NameOf(domain.Get(DomainKind.Type)!).IsArray ? "[]" : "");
    }

    private static Element? FindWanted(Element current, PlanningContext context) => context.Source.Find(context.ToSource(current.Id));

    private static bool HaveSameAttributes(Element current, Element wanted) =>
        AttributeKind.Of(current).Select(attribute => attribute.Id.Name.Name).SequenceEqual(AttributeKind.Of(wanted).Select(attribute => attribute.Id.Name.Name), StringComparer.Ordinal);
}
