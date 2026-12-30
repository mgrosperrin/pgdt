using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;

namespace PGDT.Elements.Routines;

/// <summary>Changes a routine.</summary>
internal static class RoutinePlan
{
    /// <summary>The operations for a Difference.</summary>
    /// <param name="difference">The change.</param>
    /// <param name="word"><c>FUNCTION</c> or <c>PROCEDURE</c>.</param>
    public static IEnumerable<Operation> Plan(Difference difference, string word)
    {
        var id = difference.Id;
        if (difference.Kind == DifferenceKind.Drop)
        {
            yield return new(id, OperationKind.Drop, $"DROP {word} {RoutineDefinition.NameToSql(difference.Target!.Id)}", RoutineMessages.PlanDropRoutine(id));
            yield break;
        }

        var routine = difference.Source!;
        if (difference.Kind == DifferenceKind.Create)
        {
            yield return WithSettings(new(id, OperationKind.Create, $"CREATE {RoutineDefinition.ToSql(routine)}", RoutineMessages.PlanCreateRoutine(id)), routine);
        }
        else if (MustWriteAgain(difference))
        {
            yield return WithSettings(new(id, OperationKind.Replace, $"CREATE OR REPLACE {RoutineDefinition.ToSql(routine)}", RoutineMessages.PlanReplaceRoutine(id)), routine);
        }
        else if (string.Join(' ', Changes(difference)) is { Length: > 0 } changes)
        {
            yield return new(id, OperationKind.Alter, $"ALTER {word} {RoutineDefinition.NameToSql(id)} {changes}", RoutineMessages.PlanAlterRoutine(id));
        }

        if (difference.Kind == DifferenceKind.Create ? routine.Comment is not null : difference.Find(ElementProperty.Comment) is not null)
        {
            yield return new(id, OperationKind.Alter, $"COMMENT ON {word} {RoutineDefinition.NameToSql(id)} IS {SqlLiteral.Quote(routine.Comment)}", RoutineMessages.PlanCommentRoutine(id));
        }
    }

    private static readonly ImmutableArray<(string Name, string Value)> Unchecked = [("check_function_bodies", "off")];

    /// <summary>
    /// PostgreSQL reads the text of the body when it creates the function, and must find what it names. It also accepts any
    /// text without a look, which only happens when nothing else works: a mistake would then come out at the first call.
    /// </summary>
    private static Operation WithSettings(Operation operation, Element routine) => routine.Get(RoutineDefinition.Body) is null ? operation : operation with
    {
        // Without scripts, neither the right order nor the search path of the text is known.
        Settings = routine.Get(RoutineDefinition.IsBodyUnread) ? Unchecked
            : routine.Get(RoutineDefinition.BodySearchPath) is { IsEmpty: false } path ? [("search_path", string.Join(", ", path.Select(SqlIdentifier.Quote)))] : [],
        SettingsWhenEarly = Unchecked,
    };

    /// <summary>Whether <c>ALTER FUNCTION</c> cannot make the change.</summary>
    private static bool MustWriteAgain(Difference difference) => RoutineDefinition.Properties
        .Except(RoutineDefinition.AttributesOf(difference.Source!).Select(attribute => attribute.Property)).Append(RoutineDefinition.Support)
        .Any(property => !ReferenceEquals(property, RoutineDefinition.Settings) && difference.Find(property) is not null
            && !(ReferenceEquals(property, RoutineDefinition.Support) && difference.Source!.Get(RoutineDefinition.Support) is not null));

    private static IEnumerable<string> Changes(Difference difference)
    {
        foreach (var (property, sql, _) in RoutineDefinition.AttributesOf(difference.Source!))
        {
            if (difference.Find(property) is not null)
            {
                yield return sql;
            }
        }

        if (difference.Find(RoutineDefinition.Settings) is null)
        {
            yield break;
        }

        var wanted = difference.Source!.Get(RoutineDefinition.Settings);
        var current = difference.Target!.Get(RoutineDefinition.Settings);
        foreach (var name in current.Keys.Where(name => !wanted.ContainsKey(name)))
        {
            yield return $"RESET {RoutineSettings.NameToSql(name)}";
        }

        foreach (var (name, value) in wanted.Where(setting => !setting.Value.Equals(current.GetValueOrDefault(setting.Key))))
        {
            yield return $"SET {RoutineSettings.ToSql(name, value)}";
        }
    }
}
