using System.Collections.Immutable;
using System.Text.RegularExpressions;
using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Elements.Expressions;
using PGDT.Elements.Queries;
using PGDT.Elements.Sequences;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
using PGDT.Elements.Views;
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

        var (path, isCertain) = RoutineResolver.SearchPathOf(element, context);
        var catalog = new ProjectCatalog(routine, context);
        PlpgsqlBody.Resolve(routine, body, context, path, isCertain);
        var needsPath = body.UnsupportedReason is not null;
        var types = new Dictionary<string, ElementId>(StringComparer.Ordinal);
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
                if (answer.IsAbsent)
                {
                    Report(ExpressionResolver.UnknownType, ExpressionMessages.PGDT2010(name));
                }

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
                if (found is not null)
                {
                    if (!reference.Groups["row"].Success && context.Symbols.Find(found) is { } table && !table.Get(ViewDefinition.HasUnknownColumns) && table.Id.Kind != SequenceKind.KindId
                        && context.Symbols.Find(ColumnKind.IdOf(found.Name, name.Name)) is null && !QueryAnalysis.IsSystemColumn(name.Name))
                    {
                        Report(ExpressionResolver.UnknownColumn, ExpressionMessages.PGDT2012(new QualifiedName(name.Name), found.Name));
                    }
                }

                // Before the name of a variable, there can be the one of its block.
                else if (catalog.ResolveRelation(relation, path).IsAbsent && (relation.Parts.Length > 1 || (relation.Name != routine.Id.Name.Name && !element.Get(RoutineDefinition.Body)!.Contains("<<", StringComparison.Ordinal))))
                {
                    Report(ExpressionResolver.UnknownRelation, ExpressionMessages.PGDT2014(relation));
                }
            }

            if (found is not null)
            {
                types.Add(written, reference.Success && !reference.Groups["row"].Success ? ColumnKind.IdOf(found.Name, name.Name) : found);
                context.AddDependency(routine.Id, found, DependencyKind.Soft, location: routine.Origin);
            }
        }

        var collations = new Dictionary<string, ElementId>(StringComparer.Ordinal);
        foreach (var written in body.Variables.Select(variable => variable.Collation).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            var name = QualifiedName.Parse(written);
            var answer = catalog.ResolveName(CatalogNameKind.Collation, name, path);
            if (answer.IsAbsent)
            {
                Report(ExpressionResolver.UnknownCollation, ExpressionMessages.PGDT2013(name));
            }

            if (answer.IsFound && catalog.FindOwner(CatalogNameKind.Collation, answer.Items[0]) is { } collation)
            {
                needsPath |= name.Parts.Length == 1;
                collations.Add(written, collation.Id);
                context.AddDependency(routine.Id, collation.Id, DependencyKind.Soft, location: routine.Origin);
            }
        }

        if (types.Count + collations.Count > 0)
        {
            var text = body.Content;
            foreach (var span in body.Variables.Where(variable => types.ContainsKey(variable.TypeName)).Select(variable => variable.BodySpan)
                .Concat(body.Variables.Where(variable => variable.Collation is { } collation && collations.ContainsKey(collation)).Select(variable => variable.CollationSpan)).OrderByDescending(span => span.Start))
            {
                text = text.Remove(span.Start, span.Length);
            }

            // For each variable, its type and then its collation.
            ImmutableArray<ElementId> used =
            [
                .. body.Variables.SelectMany(variable => new[] { types.GetValueOrDefault(variable.TypeName), variable.Collation is { } collation ? collations.GetValueOrDefault(collation) : null })
                    .OfType<ElementId>(),
            ];
            routine.Set(RoutineDefinition.ResolvedBody, text).Set(RoutineDefinition.DeclaredTypes, used);
        }

        void Report(DiagnosticDescriptor descriptor, Message message)
        {
            if (isCertain)
            {
                context.Diagnostics.Add(new(descriptor, routine.Origin, message));
            }
        }

        if (needsPath && RoutineSettings.SearchPathOf(element) is null)
        {
            routine.Set(RoutineDefinition.BodySearchPath, path);
        }
    }

    /// <summary>The name before <c>%TYPE</c> or <c>%ROWTYPE</c>, or <see langword="null"/> for another type.</summary>
    /// <param name="written">The type as written.</param>
    public static (QualifiedName? Name, bool IsRow)? ReadReference(string written) =>
        Reference().Match(written) is { Success: true } reference ? (TypeNames.NameOf(reference.Groups["name"].Value).Name, reference.Groups["row"].Success) : null;

    [GeneratedRegex(@"^(?<name>.+?)\s*%\s*(type|(?<row>rowtype))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Reference();
}
