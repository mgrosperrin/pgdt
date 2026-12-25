using System.Collections.Immutable;
using PGDT.Core.Modeling;
using PgSqlParser;

namespace PGDT.Elements.Routines;

/// <summary>An argument of a function or of a procedure, or a column of the table that a function returns.</summary>
/// <param name="Name">Its name, if it has one.</param>
/// <param name="Type">Its type, without any length: PostgreSQL forgets it.</param>
/// <param name="Mode">What it is for: one of the constants.</param>
/// <param name="Default">Its default value.</param>
internal sealed record RoutineArgument(string? Name, string Type, string Mode = RoutineArgument.In, string? Default = null)
{
    /// <summary>Given by the caller.</summary>
    public const string In = "in";

    /// <summary>Returned.</summary>
    public const string Out = "out";

    /// <summary>Both.</summary>
    public const string InOut = "inout";

    /// <summary>Any number of values.</summary>
    public const string Variadic = "variadic";

    /// <summary>A column after <c>RETURNS TABLE</c>.</summary>
    public const string Table = "table";

    /// <summary>Whether the caller gives it.</summary>
    public bool IsInput => Mode is In or InOut or Variadic;

    /// <summary>The arguments in the value of <see cref="RoutineDefinition.Arguments"/>.</summary>
    public static ImmutableArray<RoutineArgument> Read(ImmutableArray<PropertyValue> values) => [.. values.OfType<PropertyValue.Map>().Select(map => new RoutineArgument(
        (map.Entries.GetValueOrDefault("name") as PropertyValue.Text)?.Value,
        ((PropertyValue.Text)map.Entries["type"]).Value,
        (map.Entries.GetValueOrDefault("mode") as PropertyValue.Text)?.Value ?? In,
        (map.Entries.GetValueOrDefault("default") as PropertyValue.Sql)?.Value))];

    /// <summary>The value to store.</summary>
    public static ImmutableArray<PropertyValue> ToValue(IEnumerable<RoutineArgument> arguments) => [.. arguments.Select(argument => argument.ToValue())];

    /// <summary>What the parser calls a mode.</summary>
    public static string ModeOf(FunctionParameterMode mode) => mode switch
    {
        FunctionParameterMode.FuncParamOut => Out,
        FunctionParameterMode.FuncParamInout => InOut,
        FunctionParameterMode.FuncParamVariadic => Variadic,
        FunctionParameterMode.FuncParamTable => Table,
        _ => In,
    };

    /// <summary>What <c>pg_proc</c> calls a mode.</summary>
    public static string ModeOf(char mode) => mode switch
    {
        'o' => Out,
        'b' => InOut,
        'v' => Variadic,
        't' => Table,
        _ => In,
    };

    /// <summary>The argument as SQL.</summary>
    /// <param name="isForPeople">Whether its name only has quotes when it needs them.</param>
    public string ToSql(bool isForPeople = false) => string.Concat(
        Mode switch
        {
            Out => "OUT ",
            InOut => "INOUT ",
            Variadic => "VARIADIC ",
            _ => "",
        },
        Name is null ? "" : (isForPeople ? SqlIdentifier.ToDisplay(Name) : SqlIdentifier.Quote(Name)) + " ",
        Type,
        Default is null ? "" : $" DEFAULT {Default}");

    private PropertyValue.Map ToValue()
    {
        var entries = new Dictionary<string, PropertyValue>(StringComparer.Ordinal) { ["type"] = new PropertyValue.Text(Type) };
        if (Name is not null)
        {
            entries["name"] = new PropertyValue.Text(Name);
        }

        if (Mode != In)
        {
            entries["mode"] = new PropertyValue.Text(Mode);
        }

        if (Default is not null)
        {
            entries["default"] = new PropertyValue.Sql(Default);
        }

        return new(entries);
    }
}
