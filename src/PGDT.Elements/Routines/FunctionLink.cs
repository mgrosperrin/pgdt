using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Types;

namespace PGDT.Elements.Routines;

/// <summary>
/// A function that an object names without its arguments, which are those that the object gives: the functions of an
/// aggregate, of an operator or of a cast. The property has its complete name.
/// </summary>
internal static class FunctionLink
{
    /// <summary>Finds the function, and records that the element needs it.</summary>
    /// <param name="written">The name as written.</param>
    /// <param name="types">The types that the object gives.</param>
    /// <param name="element">What names it.</param>
    /// <param name="context">The project.</param>
    /// <param name="isExact">Whether PostgreSQL only accepts these very types, and not others that they can become.</param>
    /// <returns>The complete name, and the function when it is certain.</returns>
    public static (string Name, CatalogRoutine? Routine) Resolve(string written, ImmutableArray<string> types, ElementBuilder element, ResolutionContext context, bool isExact)
    {
        var name = QualifiedName.Parse(written);
        var catalog = new ProjectCatalog(element, context);
        var calls = new CallTypes(catalog, context.Options.SearchPath, _ => null);
        var answer = catalog.ResolveRoutines(name, context.Options.SearchPath, types.Length);
        ImmutableArray<QualifiedName?> known = [.. types.Select(type => TypeNames.Parse(type) is { } parsed ? calls.Resolve(parsed) : null)];
        answer = answer with
        {
            Items = [.. answer.Items.Where(item => item.Kind == CatalogRoutineKind.Function && (!isExact || known.Contains(null) || item.CallArguments.Select(argument => argument.Type).SequenceEqual(known!)))],
        };
        catalog.Use(answer);
        if (!answer.IsFound)
        {
            // A name that is also the one of a type is a conversion in an expression, but not here.
            if (answer.IsAbsent || catalog.ResolveRoutines(name, context.Options.SearchPath).IsAbsent || (name.Parts.Length > 1 && catalog.FindRoutines(name).IsComplete))
            {
                context.Diagnostics.Add(new(ExpressionResolver.UnknownFunction, element.Origin, ExpressionMessages.PGDT2011(name, types.Length)));
            }

            return (written, null);
        }

        var chosen = answer.Items is [var only] ? only : known.Contains(null) ? null : calls.Choose(answer.Items, known!);
        foreach (var possible in (chosen is null ? answer.Items : [chosen]).Select(catalog.FindOwner).OfType<Element>().Where(owner => !owner.Id.Equals(element.Id)))
        {
            context.AddDependency(element.Id, possible.Id, chosen is null ? DependencyKind.Soft : DependencyKind.Normal, location: element.Origin);
        }

        return ((chosen ?? answer.Items[0]).Name.ToString(), chosen);
    }

    /// <summary>The name once something is renamed. With overloads, only what needs the function that is renamed follows it.</summary>
    public static string? Rewrite(string? name, Element before, RenamedNames names) =>
        name is null || (Overloads.Exist(names) && names.Before.Dependencies.DependenciesOf(before.Id).All(dependency => !dependency.DependsOn.Equals(names.From))) ? name
            : new SqlNames(names).InName(RoutineDefinition.Scope, name);
}
