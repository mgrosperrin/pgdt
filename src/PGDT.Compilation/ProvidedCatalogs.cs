using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;

namespace PGDT.Compilation;

/// <summary>
/// The services of a compilation, with the objects of a new database and what the elements of the project bring, such
/// as those of extensions. The same instance as before when nothing changed, because everything depends on it.
/// </summary>
internal sealed record ProvidedCatalogs(KindServices Services, ImmutableArray<Element> Sources)
{
    public static ProvidedCatalogs Add(CompilationSettings settings, IEnumerable<BoundElement> bound, ResolvedElements? previous)
    {
        ImmutableArray<Element> sources =
        [
            .. bound.Where(item => item is { IsSupplement: false, Target: null } && settings.Kinds.Get(item.Element.Id.Kind) is ICatalogSource)
                .Select(item => item.Element).OrderBy(element => element.Id),
        ];
        if (previous is not null && previous.Provided.Sources.AsSpan().SequenceEqual(sources.AsSpan()))
        {
            return previous.Provided;
        }

        ImmutableArray<ICatalog> catalogs =
        [
            settings.Services.Get<ICatalog>(),
            .. sources.Concat(settings.Packages.Elements.Where(element => settings.Kinds.Get(element.Id.Kind) is ICatalogSource))
                .GroupBy(element => element.Id.Kind).SelectMany(group =>
                ((ICatalogSource)settings.Kinds.Get(group.Key)).GetCatalogs([.. group.DistinctBy(element => element.Id)], settings.Options, settings.Services)),
        ];
        return new(settings.Services.With<ICatalog>(new CompositeCatalog(catalogs)), sources);
    }
}
