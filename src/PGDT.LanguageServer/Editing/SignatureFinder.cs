using PGDT.Catalogs;
using PGDT.Core.Modeling;
using PGDT.Elements.Routines;
using PGDT.LanguageServer.Protocol;

namespace PGDT.LanguageServer.Editing;

/// <summary>Finds the function whose arguments are written, and which one the user is at.</summary>
internal static class SignatureFinder
{
    private const int MaximumSignatures = 30;

    /// <summary>The functions of the name before the parenthesis, or nothing.</summary>
    public static SignatureHelp? Find(ProjectSnapshot project, Cursor cursor)
    {
        var (opening, commas) = (cursor.Index - 1, 0);
        for (var depth = 0; opening >= cursor.First; opening--)
        {
            if (cursor.IsSymbol(opening, ")"))
            {
                depth++;
            }
            else if (cursor.IsSymbol(opening, "(") && depth-- == 0)
            {
                break;
            }
            else if (depth == 0 && cursor.IsSymbol(opening, ","))
            {
                commas++;
            }
        }

        if (opening <= cursor.First || cursor.NameAt(opening - 1) is not { } name)
        {
            return null;
        }

        // A statement that creates the function is not a call.
        var qualifier = cursor.QualifierBefore(opening - 1);
        var before = opening - 2 - (2 * qualifier.Length);
        if (cursor.IsOneOf(before, "FUNCTION", "PROCEDURE", "AGGREGATE") && !cursor.Is(before - 1, "EXECUTE"))
        {
            return null;
        }

        var own = project.Named([.. qualifier, name]).Where(id => id.Kind is "function" or "procedure" or "aggregate").Select(project.Model.Find).OfType<Element>().Select(ToSignature);
        IEnumerable<QualifiedName> places = qualifier.IsEmpty ? project.Manifest.Options.SearchPath.Prepend(CatalogPack.SystemSchema).Distinct().Select(schema => new QualifiedName(schema, name)) : [new([.. qualifier, name])];
        var builtIn = places.SelectMany(place => project.Result.Catalog.FindRoutines(place).Items).Where(routine => !routine.Arguments.Any(argument => argument.Type.Name == "internal"))

            // lower(text) is what people look for, more than lower(anyrange).
            .OrderBy(routine => routine.Arguments.Any(argument => argument.Type.Name.StartsWith("any", StringComparison.Ordinal))).Select(ToSignature);
        SignatureInformation[] all = [.. own.Concat(builtIn).DistinctBy(signature => signature.Label).Take(MaximumSignatures)];

        // The first one that has enough arguments.
        return all.Length == 0 ? null : new(all, Math.Max(Array.FindIndex(all, signature => signature.Parameters.Length > commas), 0), commas);
    }

    private static SignatureInformation ToSignature(Element element)
    {
        var (arguments, result) = RoutineSignature.Of(element);
        return Write(element.Id.Name.Name, arguments, result);
    }

    private static SignatureInformation ToSignature(CatalogRoutine routine) => Write(routine.Name.Name,
        routine.CallArguments.Select(argument => $"{(argument.Mode == CatalogArgumentMode.Variadic ? "VARIADIC " : "")}{(argument.Name is { } name ? name + " " : "")}{SqlTypeNames.ToDisplay(argument.Type)}"),
        routine.Returns is { } result ? (routine.ReturnsSet ? "SETOF " : "") + SqlTypeNames.ToDisplay(result) : null);

    private static SignatureInformation Write(string name, IEnumerable<string> arguments, string? result)
    {
        var label = new System.Text.StringBuilder(SqlIdentifier.ToDisplay(name)).Append('(');
        var parameters = new List<ParameterInformation>();
        foreach (var argument in arguments)
        {
            label.Append(parameters.Count > 0 ? ", " : "");
            parameters.Add(new([label.Length, label.Length + argument.Length]));
            label.Append(argument);
        }

        label.Append(')');
        return new(result is null ? label.ToString() : $"{label} → {result}", [.. parameters]);
    }
}
