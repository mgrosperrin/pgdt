using System.Collections.Immutable;
using PGDT.Core.Modeling;
using PGDT.Elements.Aggregates;

namespace PGDT.Elements.Routines;

/// <summary>What someone who calls a function, a procedure or an aggregate writes and gets, as SQL.</summary>
/// <param name="Arguments">What the call gives, in order: <c>first integer DEFAULT 1</c>.</param>
/// <param name="Result">The type of the result, or <see langword="null"/> when nothing says it.</param>
public sealed record RoutineSignature(ImmutableArray<string> Arguments, string? Result)
{
    /// <summary>Reads the signature of an element.</summary>
    public static RoutineSignature Of(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var isAggregate = element.Id.Kind == AggregateKind.KindId;
        var arguments = RoutineArgument.Read(element.Get(isAggregate ? AggregateKind.Arguments : RoutineDefinition.Arguments));
        var result = isAggregate ? null : element.Get(RoutineDefinition.Returns);
        return new(
            [.. arguments.Where(argument => argument.IsInput).Select(argument => argument.ToSql(isForPeople: true))],
            result is not null ? (element.Get(RoutineDefinition.ReturnsSet) ? "SETOF " : "") + result
                : arguments.Any(argument => argument.Mode == RoutineArgument.Table) ? $"TABLE ({string.Join(", ", arguments.Where(argument => argument.Mode == RoutineArgument.Table).Select(argument => argument.ToSql(isForPeople: true)))})" : null);
    }
}
