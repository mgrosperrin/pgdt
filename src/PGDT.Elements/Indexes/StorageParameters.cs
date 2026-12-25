using System.Collections.Immutable;
using System.Globalization;
using PGDT.Core.Modeling;
using PgSqlParser;

namespace PGDT.Elements.Indexes;

/// <summary>What is after <c>WITH</c>, such as <c>fillfactor</c>. The server keeps the text of the value.</summary>
internal static class StorageParameters
{
    private static readonly ImmutableArray<(string Name, bool IsFlag)> Vacuum =
    [
        ("autovacuum_enabled", true), ("vacuum_truncate", true), ("vacuum_index_cleanup", false), ("autovacuum_vacuum_threshold", false), ("autovacuum_vacuum_max_threshold", false),
        ("autovacuum_vacuum_scale_factor", false), ("autovacuum_vacuum_insert_threshold", false), ("autovacuum_vacuum_insert_scale_factor", false),
        ("autovacuum_vacuum_cost_delay", false), ("autovacuum_vacuum_cost_limit", false), ("autovacuum_freeze_min_age", false), ("autovacuum_freeze_max_age", false),
        ("autovacuum_freeze_table_age", false), ("autovacuum_multixact_freeze_min_age", false), ("autovacuum_multixact_freeze_max_age", false),
        ("autovacuum_multixact_freeze_table_age", false), ("log_autovacuum_min_duration", false), ("vacuum_max_eager_freeze_failure_rate", false),
    ];

    // Those of the methods that PostgreSQL has itself, and whether the value is true or false.
    private static readonly ImmutableDictionary<string, ImmutableDictionary<string, bool>> Known = new Dictionary<string, ImmutableDictionary<string, bool>>(StringComparer.Ordinal)
    {
        ["btree"] = Of(("fillfactor", false), ("deduplicate_items", true)),
        ["hash"] = Of(("fillfactor", false)),
        ["gist"] = Of(("fillfactor", false), ("buffering", false)),
        ["spgist"] = Of(("fillfactor", false)),
        ["gin"] = Of(("fastupdate", true), ("gin_pending_list_limit", false)),
        ["brin"] = Of(("pages_per_range", false), ("autosummarize", true)),

        // Not a method of indexes: the rows of a materialized view.
        ["heap"] = Of(
        [
            ("fillfactor", false), ("toast_tuple_target", false), ("parallel_workers", false), ("user_catalog_table", true),
            .. Vacuum, ("autovacuum_analyze_threshold", false), ("autovacuum_analyze_scale_factor", false), .. Vacuum.Select(parameter => ("toast." + parameter.Name, parameter.IsFlag)),
        ]),
    }.ToImmutableDictionary(StringComparer.Ordinal);

    /// <summary>No parameter.</summary>
    public static ImmutableSortedDictionary<string, string> None { get; } = ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    /// <summary>Whether a method has a parameter, or <see langword="null"/> for a method of an extension.</summary>
    public static bool? Has(string method, string parameter) => Known.TryGetValue(method, out var parameters) ? parameters.ContainsKey(parameter) : null;

    /// <summary>The parameters of a script or of the server. The last one with a name wins; <see cref="StatementOptions"/> reports the others.</summary>
    public static ImmutableSortedDictionary<string, string> Read(IEnumerable<Node> options) => None.SetItems(options.Select(node => node.DefElem)
        .Select(option => KeyValuePair.Create(option.Defnamespace.Length == 0 ? option.Defname : $"{option.Defnamespace}.{option.Defname}", ValueOf(option))));

    /// <summary>The one way to write each value: <c>on</c>, <c>yes</c> and <c>true</c> are the same.</summary>
    public static ImmutableSortedDictionary<string, string> Normalize(string method, ImmutableSortedDictionary<string, string> parameters) => !Known.TryGetValue(method, out var known)
        ? parameters
        : None.AddRange(parameters.Select(item => KeyValuePair.Create(item.Key, known.GetValueOrDefault(item.Key) ? FlagOf(item.Value) : NumberOf(item.Value))));

    /// <summary>The value to store.</summary>
    public static PropertyValue.Map ToValue(ImmutableSortedDictionary<string, string> parameters) =>
        new(parameters.Select(item => KeyValuePair.Create(item.Key, (PropertyValue)new PropertyValue.Text(item.Value))));

    /// <summary>Reads what <see cref="ToValue"/> made.</summary>
    public static ImmutableSortedDictionary<string, string> FromValue(PropertyValue? value) => value is PropertyValue.Map map
        ? None.AddRange(map.Entries.Select(item => KeyValuePair.Create(item.Key, item.Value.ToString()!)))
        : None;

    /// <summary>The list between the parentheses.</summary>
    public static string ToSql(ImmutableSortedDictionary<string, string> parameters) => string.Join(", ", parameters.Select(item =>
        $"{new QualifiedName([.. item.Key.Split('.')]).ToSql()} = {(long.TryParse(item.Value, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? item.Value : SqlLiteral.Quote(item.Value))}"));

    /// <summary>Whether a value is true or false, or <see langword="null"/> when it is neither.</summary>
    public static bool? ReadFlag(string value) => FlagOf(value) switch { "true" => true, "false" => false, _ => null };

    /// <summary>The value of an option as a text. Without any, it is true.</summary>
    public static string ValueOf(DefElem option) => option.Arg switch
    {
        null => "true",
        { String: { } text } => text.Sval,
        { Integer: { } number } => number.Ival.ToString(CultureInfo.InvariantCulture),
        { Float: { } number } => number.Fval,
        { Boolean: { } flag } => flag.Boolval ? "true" : "false",
        { TypeName: { } type } => string.Join('.', type.Names.Select(name => name.String.Sval)),
        var other => other.ToString(),
    };

    private static string NumberOf(string value) => long.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        ? number.ToString(CultureInfo.InvariantCulture) : value.Trim().ToLowerInvariant();

    // The start of a word is enough for PostgreSQL (parse_bool).
    private static string FlagOf(string value) => value.Trim().ToLowerInvariant() switch
    {
        "1" or "on" or "t" or "tr" or "tru" or "true" or "y" or "ye" or "yes" => "true",
        "0" or "of" or "off" or "f" or "fa" or "fal" or "fals" or "false" or "n" or "no" => "false",
        var other => other,
    };

    private static ImmutableDictionary<string, bool> Of(params (string Name, bool IsFlag)[] parameters) =>
        parameters.ToImmutableDictionary(item => item.Name, item => item.IsFlag, StringComparer.Ordinal);
}
