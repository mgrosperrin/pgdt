using System.Collections.Immutable;
using System.Globalization;
using PGDT.Core.Modeling;
using PgSqlParser;

namespace PGDT.Elements.Routines;

/// <summary>The settings that a function has while it runs.</summary>
internal static class RoutineSettings
{
    /// <summary>The setting that tells where names without a schema are.</summary>
    public const string SearchPath = "search_path";

    // Their value is a list of names, which PostgreSQL quotes one by one.
    private static readonly ImmutableHashSet<string> Lists =
        [SearchPath, "temp_tablespaces", "session_preload_libraries", "shared_preload_libraries", "local_preload_libraries", "unix_socket_directories"];

    /// <summary>What a script says, or <see langword="null"/> when the value is not a constant.</summary>
    public static PropertyValue? Read(VariableSetStmt statement)
    {
        ImmutableArray<string?> values = [.. statement.Args.Select(argument => argument.AConst switch
        {
            { ValCase: A_Const.ValOneofCase.Ival } number => number.Ival.Ival.ToString(CultureInfo.InvariantCulture),
            { ValCase: A_Const.ValOneofCase.Fval } number => number.Fval.Fval,
            { ValCase: A_Const.ValOneofCase.Sval } text => text.Sval.Sval,
            _ => null,
        })];
        return values.Contains(null) ? null : ToValue(statement.Name, values!, isServer: false);
    }

    /// <summary>What the server says: the name and the value of each one.</summary>
    public static ImmutableSortedDictionary<string, PropertyValue> Read(IEnumerable<string> settings) => settings.Select(setting => setting.Split('=', 2))
        .ToImmutableSortedDictionary(setting => NameOf(setting[0]), setting => ToValue(setting[0], [setting[1]], isServer: true), StringComparer.Ordinal);

    /// <summary>The name of a setting, which PostgreSQL finds whatever its case.</summary>
    public static string NameOf(string name) => name.ToLowerInvariant();

    /// <summary>The schemas where the names of the body are, or <see langword="null"/> when the function does not say it.</summary>
    public static ImmutableArray<string>? SearchPathOf(Element routine) => routine.Get(RoutineDefinition.Settings).GetValueOrDefault(SearchPath) is PropertyValue.List schemas
        ? [.. schemas.Items.Select(schema => schema.ToString()!)] : null;

    /// <summary>Each one as it is after <c>SET</c>.</summary>
    public static IEnumerable<string> ToSql(ImmutableSortedDictionary<string, PropertyValue> settings) => settings.Select(setting => ToSql(setting.Key, setting.Value));

    /// <summary>A setting as it is after <c>SET</c>.</summary>
    public static string ToSql(string name, PropertyValue value) =>
        $"{NameToSql(name)} TO {(value is PropertyValue.List list ? string.Join(", ", list.Items.Select(item => SqlLiteral.Quote(item.ToString()))) : SqlLiteral.Quote(value.ToString()))}";

    /// <summary>A name, which has a dot for a setting of an extension.</summary>
    public static string NameToSql(string name) => string.Join('.', name.Split('.').Select(SqlIdentifier.Quote));

    private static PropertyValue ToValue(string name, ImmutableArray<string> values, bool isServer) => Lists.Contains(NameOf(name))
        ? new PropertyValue.List([.. (isServer ? RoutineDefinition.Split(values[0]).Select(Unquote) : values).Select(value => new PropertyValue.Text(value))])
        : new PropertyValue.Text(string.Join(", ", values));

    private static string Unquote(string name) => name is ['"', .. var inside, '"'] ? inside.Replace("\"\"", "\"", StringComparison.Ordinal) : name;
}
