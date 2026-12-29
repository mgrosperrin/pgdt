using System.Collections.Immutable;
using Google.Protobuf;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;

namespace PGDT.Elements.Routines;

/// <summary>Compares two versions of a routine.</summary>
internal static class RoutineComparison
{
    /// <summary>Compares a property.</summary>
    /// <returns><see langword="null"/> to compare the values as they are.</returns>
    public static ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(context);
        if (ReferenceEquals(definition, RoutineDefinition.Arguments))
        {
            return CompareArguments(RoutineDefinition.ArgumentsOf(source), RoutineDefinition.ArgumentsOf(target), context);
        }

        return ReferenceEquals(definition, RoutineDefinition.SqlBody) && source.Get(RoutineDefinition.SqlBody) is { } wanted && target.Get(RoutineDefinition.SqlBody) is { } current
            ? CompareBodies(wanted, source, current, target, context)
            : null;
    }

    /// <summary>Whether <c>CREATE OR REPLACE</c> refuses the change: what calls the function relies on it.</summary>
    public static bool MustReplace(Element source, Element target)
    {
        ImmutableArray<RoutineArgument> wanted = RoutineDefinition.ArgumentsOf(source), current = RoutineDefinition.ArgumentsOf(target);
        return source.Get(RoutineDefinition.Returns) != target.Get(RoutineDefinition.Returns)
            || source.Get(RoutineDefinition.ReturnsSet) != target.Get(RoutineDefinition.ReturnsSet)
            || source.Get(RoutineDefinition.IsWindow) != target.Get(RoutineDefinition.IsWindow)
            || ((source.Get(RoutineDefinition.Returns) ?? "record") == "record" && !OutputOf(wanted).SequenceEqual(OutputOf(current)))
            || wanted.Count(argument => argument.Default is not null) < current.Count(argument => argument.Default is not null)
            || wanted.Where(argument => argument.IsInput).Zip(current.Where(argument => argument.IsInput))
                .Any(pair => (pair.Second.Name is not null && pair.First.Name != pair.Second.Name) || IsVariadic(pair.First) != IsVariadic(pair.Second));

        static IEnumerable<(string? Name, string Type)> OutputOf(ImmutableArray<RoutineArgument> arguments) =>
            arguments.Where(argument => argument.Mode is not (RoutineArgument.In or RoutineArgument.Variadic)).Select(argument => (argument.Name, argument.Type));

        static bool IsVariadic(RoutineArgument argument) => argument.Mode == RoutineArgument.Variadic;
    }

    private static ComparisonResult CompareArguments(ImmutableArray<RoutineArgument> wanted, ImmutableArray<RoutineArgument> current, ComparisonContext context)
    {
        if (!wanted.Select(argument => argument with { Default = null }).SequenceEqual(current.Select(argument => argument with { Default = null })))
        {
            return ComparisonResult.Different;
        }

        ComparisonResult[] results = [.. wanted.Zip(current, (left, right) => (left.Default, right.Default) switch
        {
            (null, null) => ComparisonResult.Equal,
            ({ } source, { } target) => ColumnKind.CompareDefaults(source, TypeNames.BaseOf(left.Type, context.Source), target, TypeNames.BaseOf(right.Type, context.Target), context),
            _ => ComparisonResult.Different,
        })];
        return Worst(results);
    }

    private static ComparisonResult CompareBodies(string wanted, Element source, string current, Element target, ComparisonContext context)
    {
        if (wanted == current)
        {
            return ComparisonResult.Equal;
        }

        ImmutableArray<IMessage> left = RoutineBody.Parse(wanted), right = RoutineBody.Parse(current);
        return left.IsEmpty || right.IsEmpty ? ComparisonResult.Unverifiable
            : left.Length != right.Length ? ComparisonResult.Different
            : Worst([.. left.Zip(right, (one, other) => RoutineQueries.Compare(one, source, context.Source, other, target, context.Target))]);
    }

    private static ComparisonResult Worst(ComparisonResult[] results) => results.Contains(ComparisonResult.Different) ? ComparisonResult.Different
        : results.Contains(ComparisonResult.Unverifiable) ? ComparisonResult.Unverifiable
        : ComparisonResult.Equal;
}
