using System.Collections.Immutable;
using Google.Protobuf;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Queries;
using PGDT.Elements.Types;

namespace PGDT.Elements.Routines;

/// <summary>Whether the last statement of a function in SQL gives its result, as PostgreSQL checks it (<c>check_sql_fn_retval</c>).</summary>
internal static class RoutineResult
{
    private const string Record = "record";

    /// <summary>Whether PostgreSQL refuses the result, for certain.</summary>
    /// <param name="last">The last statement, or <see langword="null"/> when there is none.</param>
    /// <param name="analysis">What it means, when it is a query.</param>
    /// <param name="routine">The function.</param>
    /// <param name="source">What is known.</param>
    public static bool IsWrong(IMessage? last, QueryAnalysis? analysis, Element routine, QuerySource source)
    {
        var outputs = OutputsOf(routine);
        var returned = routine.Get(RoutineDefinition.Returns);
        if (returned == "void" || (returned is null && outputs.IsEmpty))
        {
            return false;
        }

        if (last is null || analysis is null)
        {
            return true;
        }

        if (analysis.Output is not { IsComplete: true, Columns: var columns })
        {
            return false;
        }

        if (returned is null || returned == Record)
        {
            // One row can be the whole result.
            return outputs.IsEmpty ? columns.IsEmpty
                : !(columns is [var row] && (row.Type is null || TypeNames.Parse(row.Type) is { } type && analysis.Calls.Resolve(type) is { } name && source.AttributesOf(analysis.Calls.BaseOf(name)) is { IsEmpty: false }))
                    && columns is not [{ Type: Record }] && !AreAccepted(columns, [.. outputs.Select(output => output.Type)], analysis.Calls);
        }

        if (TypeNames.Parse(returned) is not { } parsed || analysis.Calls.Resolve(parsed) is not { } wanted)
        {
            return false;
        }

        ImmutableArray<QueryColumn> parts = source.AttributesOf(analysis.Calls.BaseOf(wanted));
        return parts.IsEmpty ? !AreAccepted(columns, [returned], analysis.Calls)
            : !(columns is [var single] && (single.Type is null or Record || single.Type == returned)) && !AreAccepted(columns, [.. parts.Select(part => part.Type)], analysis.Calls);
    }

    /// <summary>The result that the function must give, as SQL.</summary>
    public static string Describe(Element routine) => OutputsOf(routine) is { Length: > 1 } outputs
        ? $"({string.Join(", ", outputs.Select(output => output with { Mode = RoutineArgument.In }).Select(output => output.ToSql()))})" : routine.Get(RoutineDefinition.Returns) ?? OutputsOf(routine)[0].Type;

    private static ImmutableArray<RoutineArgument> OutputsOf(Element routine) =>
        [.. RoutineDefinition.ArgumentsOf(routine).Where(argument => argument.Mode is not (RoutineArgument.In or RoutineArgument.Variadic))];

    private static bool AreAccepted(ImmutableArray<QueryColumn> columns, ImmutableArray<string?> types, CallTypes calls) => columns.Length == types.Length
        && columns.Zip(types).All(pair => pair.First.Type is null || pair.Second is null || pair.First.Type == "unknown"
            || TypeNames.Parse(pair.First.Type) is not { } from || TypeNames.Parse(pair.Second) is not { } to
            || calls.Resolve(from) is not { } source || calls.Resolve(to) is not { } target || calls.CanAssign(source, target) != false);
}
