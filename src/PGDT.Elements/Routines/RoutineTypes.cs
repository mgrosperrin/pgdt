using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Elements.Types;

namespace PGDT.Elements.Routines;

/// <summary>The types that a language accepts for arguments and results.</summary>
internal static class RoutineTypes
{
    private static readonly ImmutableHashSet<string> Any = ["anyelement", "anyarray", "anynonarray", "anyenum", "anyrange", "anymultirange"];

    private static readonly ImmutableHashSet<string> AnyCompatible = ["anycompatible", "anycompatiblearray", "anycompatiblenonarray", "anycompatiblerange", "anycompatiblemultirange"];

    /// <summary>The types that PostgreSQL refuses, with the key words of their place.</summary>
    /// <param name="returned">The type of the result.</param>
    /// <param name="arguments">The arguments.</param>
    /// <param name="language">The language.</param>
    /// <param name="catalog">What is known.</param>
    public static IEnumerable<(string Type, string Place)> FindWrong(string? returned, ImmutableArray<RoutineArgument> arguments, string language, ProjectCatalog catalog)
    {
        ImmutableArray<string> inputs = [.. arguments.Where(argument => argument.IsInput).Select(argument => argument.Type)];
        foreach (var argument in arguments)
        {
            if (argument.Mode == RoutineArgument.Variadic && argument.Type is not ("anyarray" or "anycompatiblearray" or "\"any\"") && KindOf(argument.Type) is not (null or CatalogTypeKind.Array))
            {
                yield return (argument.Type, "VARIADIC");
            }
            else if (argument.IsInput && KindOf(argument.Type) == CatalogTypeKind.Pseudo && !IsPolymorphic(argument.Type) && (language == "sql" || (language == "plpgsql" && argument.Type != "record")))
            {
                yield return (argument.Type, "IN");
            }
            else if (!argument.IsInput && KindOf(argument.Type) == CatalogTypeKind.Pseudo && NeedsInput(argument.Type))
            {
                yield return (argument.Type, "OUT");
            }
        }

        if (returned is null || KindOf(returned) != CatalogTypeKind.Pseudo)
        {
            yield break;
        }

        // RETURNS record is what several OUT arguments give.
        if (NeedsInput(returned)
            || (language == "sql" && !IsPolymorphic(returned) && returned is not ("record" or "void"))
            || (language == "plpgsql" && !IsPolymorphic(returned) && returned is not ("record" or "void" or "trigger" or "event_trigger"))
            || (language == "plpgsql" && returned is "trigger" or "event_trigger" && !inputs.IsEmpty))
        {
            yield return (returned, "RETURNS");
        }

        CatalogTypeKind? KindOf(string type) => TypeNames.Parse(type) is { } name
            && catalog.ResolveType(new([.. name.Names.Select(part => part.String.Sval)]), []) is { IsFound: true } answer ? name.ArrayBounds.Count > 0 ? CatalogTypeKind.Array : answer.Items[0].Kind : null;

        // The arguments tell what the result is.
        bool NeedsInput(string type) => type switch
        {
            "anyrange" or "anymultirange" => !inputs.Any(input => input is "anyrange" or "anymultirange"),
            "anycompatiblerange" or "anycompatiblemultirange" => !inputs.Any(input => input is "anycompatiblerange" or "anycompatiblemultirange"),
            "internal" => !inputs.Contains("internal"),
            _ => (Any.Contains(type) && !inputs.Any(Any.Contains)) || (AnyCompatible.Contains(type) && !inputs.Any(AnyCompatible.Contains)),
        };
    }

    private static bool IsPolymorphic(string type) => Any.Contains(type) || AnyCompatible.Contains(type);
}
