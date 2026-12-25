using System.Text.RegularExpressions;
using PGDT.Catalogs;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.Elements.Routines;

/// <summary>The types of the variables of a function in PL/pgSQL. PostgreSQL looks for them when it creates the function.</summary>
internal static partial class DeclaredTypes
{
    /// <summary>Records what the variables need, and the search path when a name has no schema.</summary>
    public static void Resolve(ElementBuilder routine, ResolutionContext context)
    {
        var element = routine.Build();
        if (element.Get(RoutineDefinition.Body) is null)
        {
            // Already reported with the script.
            return;
        }

        var script = PostgresSqlParser.Instance.ParseScript(SourceText.From($"CREATE {RoutineDefinition.ToSql(element)}"));
        if (script.Statements is not [var statement] || PostgresSqlParser.Instance.ParsePlpgsql(statement) is not { Error: null } body)
        {
            return;
        }

        var (path, _) = RoutineResolver.SearchPathOf(element, context);
        var catalog = new ProjectCatalog(routine, context);
        var needsPath = body.UnsupportedReason is not null;
        foreach (var written in body.Variables.Select(variable => variable.TypeName).Distinct(StringComparer.Ordinal))
        {
            var reference = Reference().Match(written);
            if (TypeNames.NameOf(reference.Success ? reference.Groups["name"].Value : written).Name is not { } name)
            {
                needsPath = true;
                continue;
            }

            ElementId? found;
            if (!reference.Success)
            {
                var answer = catalog.ResolveType(name, path);
                found = answer.IsFound ? catalog.FindOwner(answer.Items[0].Name)?.Id : null;
                needsPath |= name.Parts.Length == 1 && (!answer.IsFound || answer.Items[0].Name.Parts[0] != CatalogPack.SystemSchema);
            }
            else
            {
                // The name of a variable, when nothing is before it.
                var relation = reference.Groups["row"].Success ? name : name.Qualifier;
                if (relation is null)
                {
                    continue;
                }

                found = ProjectOptions.GetCandidates(relation, path).SelectMany(candidate => context.Symbols.Find(TableKind.RelationScope, candidate)).FirstOrDefault();
                needsPath |= found is not null && relation.Parts.Length == 1;
            }

            if (found is not null)
            {
                context.AddDependency(routine.Id, found, DependencyKind.Soft, location: routine.Origin);
            }
        }

        if (needsPath && RoutineSettings.SearchPathOf(element) is null)
        {
            routine.Set(RoutineDefinition.BodySearchPath, path);
        }
    }

    [GeneratedRegex(@"^(?<name>.+?)\s*%\s*(type|(?<row>rowtype))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Reference();
}
