using System.Collections.Immutable;
using System.Globalization;
using PGDT.Comparison.Normalization;
using PGDT.Core.Modeling;
using PGDT.Elements.Aggregates;
using PGDT.Elements.Types;
using PgSqlParser;

namespace PGDT.Elements.Routines;

/// <summary>What functions and procedures have in common: their properties, and the statement that makes them.</summary>
internal static class RoutineDefinition
{
    /// <summary>The set of names that functions, procedures and aggregates share.</summary>
    public const string Scope = "routine";

    /// <summary>The arguments, and the columns after <c>RETURNS TABLE</c> (<see cref="RoutineArgument"/>).</summary>
    public static readonly ElementProperty<ImmutableArray<PropertyValue>> Arguments = ElementProperty.List("arguments", RoutineMessages.RoutinePropertyArguments());

    /// <summary>The type of the result; nothing for a procedure.</summary>
    public static readonly ElementProperty<string?> Returns = ElementProperty.Text("returns", RoutineMessages.RoutinePropertyReturns(), PropertyComparison.TypeName);

    /// <summary>Whether the result is any number of rows.</summary>
    public static readonly ElementProperty<bool> ReturnsSet = ElementProperty.Flag("returnsSet", RoutineMessages.RoutinePropertyReturnsSet());

    /// <summary>The language.</summary>
    public static readonly ElementProperty<string?> Language = ElementProperty.Text("language", RoutineMessages.RoutinePropertyLanguage());

    /// <summary>The text between quotes, which PostgreSQL keeps as it is; for C, the name of the function in the library.</summary>
    public static readonly ElementProperty<string?> Body = ElementProperty.Text("body", RoutineMessages.RoutinePropertyBody());

    /// <summary>The library of a function in C.</summary>
    public static readonly ElementProperty<string?> Library = ElementProperty.Text("library", RoutineMessages.RoutinePropertyLibrary());

    /// <summary>The body that PostgreSQL reads when it creates the function: <c>RETURN ...</c> or <c>BEGIN ATOMIC ... END</c>.</summary>
    public static readonly ElementProperty<string?> SqlBody = ElementProperty.Sql("sqlBody", RoutineMessages.RoutinePropertySqlBody());

    /// <summary><c>immutable</c> or <c>stable</c>; nothing for a function that can do anything.</summary>
    public static readonly ElementProperty<string?> Volatility = ElementProperty.Text("volatility", RoutineMessages.RoutinePropertyVolatility());

    /// <summary>Whether the result is NULL as soon as an argument is.</summary>
    public static readonly ElementProperty<bool> IsStrict = ElementProperty.Flag("isStrict", RoutineMessages.RoutinePropertyStrict());

    /// <summary>Whether it has the rights of its owner.</summary>
    public static readonly ElementProperty<bool> IsSecurityDefiner = ElementProperty.Flag("isSecurityDefiner", RoutineMessages.RoutinePropertySecurityDefiner());

    /// <summary>Whether nothing but the result says something about the arguments.</summary>
    public static readonly ElementProperty<bool> IsLeakproof = ElementProperty.Flag("isLeakproof", RoutineMessages.RoutinePropertyLeakproof());

    /// <summary>Whether it is a window function.</summary>
    public static readonly ElementProperty<bool> IsWindow = ElementProperty.Flag("isWindow", RoutineMessages.RoutinePropertyWindow());

    /// <summary><c>safe</c> or <c>restricted</c>; nothing when a parallel query cannot use it.</summary>
    public static readonly ElementProperty<string?> Parallel = ElementProperty.Text("parallel", RoutineMessages.RoutinePropertyParallel());

    /// <summary>The estimated cost, when it is not the one that the language gives.</summary>
    public static readonly ElementProperty<string?> Cost = ElementProperty.Text("cost", RoutineMessages.RoutinePropertyCost());

    /// <summary>The estimated number of rows, when it is not 1000.</summary>
    public static readonly ElementProperty<string?> Rows = ElementProperty.Text("rows", RoutineMessages.RoutinePropertyRows());

    /// <summary>The function that helps the planner of queries.</summary>
    public static readonly ElementProperty<string?> Support = ElementProperty.Text("support", RoutineMessages.RoutinePropertySupport());

    /// <summary>The types that the language gets in its own way.</summary>
    public static readonly ElementProperty<ImmutableArray<string>> Transforms = ElementProperty.TextList("transforms", RoutineMessages.RoutinePropertyTransforms());

    /// <summary>The settings while it runs (<see cref="RoutineSettings"/>).</summary>
    public static readonly ElementProperty<ImmutableSortedDictionary<string, PropertyValue>> Settings = ElementProperty.Map("settings", RoutineMessages.RoutinePropertySettings());

    /// <summary>Where the text of the body is in its script (<see cref="Routines.BodyPosition"/>).</summary>
    public static readonly ElementProperty<string?> BodyPosition = ElementProperty.Text("bodyPosition", RoutineMessages.RoutinePropertyBody(), PropertyComparison.NotCompared);

    /// <summary>
    /// The search path of the project, when the text of the body has names without a schema and the function does not say
    /// where they are. PostgreSQL then only understands it with this path.
    /// </summary>
    public static readonly ElementProperty<ImmutableArray<string>> BodySearchPath = ElementProperty.TextList("bodySearchPath", RoutineMessages.RoutinePropertySettings(), PropertyComparison.NotCompared);

    /// <summary>
    /// Whether the text of the body comes from a database and not from scripts. It was right there, but nobody knows what it
    /// names: PostgreSQL does not say it.
    /// </summary>
    public static readonly ElementProperty<bool> IsBodyUnread = ElementProperty.Flag("bodyUnread", RoutineMessages.RoutinePropertyBody(), PropertyComparison.NotCompared);

    /// <summary>What the types of the variables of a body in PL/pgSQL mean in the project.</summary>
    public static readonly ElementProperty<ImmutableArray<ElementId>> DeclaredTypes = ElementProperty.ReferenceList("declaredTypes", RoutineMessages.RoutinePropertyBody(), PropertyComparison.NotCompared);

    /// <summary>
    /// What the text of a body in SQL means, in the form of <see cref="SqlBody"/>. Only there when it is certain. For a body in
    /// PL/pgSQL, the text without the types of its variables, which are in <see cref="DeclaredTypes"/>.
    /// </summary>
    public static readonly ElementProperty<string?> ResolvedBody = ElementProperty.Sql("resolvedBody", RoutineMessages.RoutinePropertyBody(), PropertyComparison.NotCompared);

    /// <summary>
    /// The columns of <c>NEW</c> and <c>OLD</c> in a body in PL/pgSQL, each with its place in the body: only the triggers tell
    /// which ones exist.
    /// </summary>
    public static readonly ElementProperty<ImmutableArray<string>> RowColumns = ElementProperty.TextList("rowColumns", RoutineMessages.RoutinePropertyBody(), PropertyComparison.NotCompared);

    /// <summary>All of them.</summary>
    public static ImmutableArray<ElementProperty> Properties { get; } =
    [
        Arguments, Returns, ReturnsSet, Language, Body, Library, SqlBody, Volatility, IsStrict, IsSecurityDefiner, IsLeakproof, IsWindow, Parallel,
        Cost, Rows, Support, Transforms, Settings, BodyPosition, BodySearchPath, IsBodyUnread, ResolvedBody, RowColumns, DeclaredTypes,
    ];

    /// <summary>Whether a kind is a function, a procedure or an aggregate.</summary>
    public static bool IsRoutine(string? kind) => kind is FunctionKind.KindId or ProcedureKind.KindId or AggregateKind.KindId;

    /// <summary>The arguments of an element.</summary>
    public static ImmutableArray<RoutineArgument> ArgumentsOf(Element routine) => RoutineArgument.Read(routine.Get(Arguments));

    /// <summary>The types that tell a routine from the others with its name.</summary>
    public static string SignatureOf(IEnumerable<RoutineArgument> arguments) => string.Join(", ", arguments.Where(argument => argument.IsInput).Select(argument => argument.Type));

    /// <summary>The types in a signature.</summary>
    public static ImmutableArray<TypeName> TypesIn(string signature) => signature.Length == 0 ? []
        : SqlTree.ParseNode($"ROW({string.Join(", ", Split(signature).Select(type => $"NULL::{type}"))})") is RowExpr { Args: var values }
            ? [.. values.Select(value => value.TypeCast?.TypeName).OfType<TypeName>()] : [];

    /// <summary>The types of a signature, one by one. A name between quotes can have a comma.</summary>
    public static ImmutableArray<string> Split(string signature)
    {
        var result = ImmutableArray.CreateBuilder<string>();
        var start = 0;
        var isQuoted = false;
        for (var index = 0; index < signature.Length; index++)
        {
            isQuoted ^= signature[index] == '"';
            if (signature[index] == ',' && !isQuoted)
            {
                result.Add(signature[start..index].Trim());
                start = index + 1;
            }
        }

        if (signature.Length > 0)
        {
            result.Add(signature[start..].Trim());
        }

        return result.ToImmutable();
    }

    /// <summary>A type as PostgreSQL keeps it for a routine: without its length.</summary>
    public static string WithoutLength(TypeName type)
    {
        var bare = type.Clone();
        bare.Typmods.Clear();
        bare.Setof = false;
        if (bare.ArrayBounds.Count > 0)
        {
            bare.ArrayBounds.Clear();
            bare.ArrayBounds.Add(new Node { Integer = new() { Ival = -1 } });
        }

        return SqlTree.NameOf(bare);
    }

    /// <summary>A type as PostgreSQL keeps it for a routine: without its length.</summary>
    public static string WithoutLength(string type) => TypeNames.Parse(type) is { } name ? WithoutLength(name) : type;

    /// <summary>The cost that a function has when nobody gives one.</summary>
    public static string DefaultCostOf(string? language) => language is "c" or "internal" ? "1" : "100";

    /// <summary>A cost or a number of rows, which PostgreSQL stores in four bytes.</summary>
    public static string? NumberOf(string text) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
        ? number.ToString("R", CultureInfo.InvariantCulture) : null;

    /// <summary>The name with the types, as statements such as <c>DROP FUNCTION</c> need it.</summary>
    public static string NameToSql(ElementId id) => $"{id.Name.ToSql()}({id.Signature})";

    /// <summary>What comes after <c>CREATE</c>, with the word for the kind.</summary>
    public static string ToSql(Element routine)
    {
        var isProcedure = routine.Id.Kind == ProcedureKind.KindId;
        var arguments = ArgumentsOf(routine);
        var lines = new List<string>
        {
            $"{(isProcedure ? "PROCEDURE" : "FUNCTION")} {routine.Id.Name.ToSql()}({string.Join(", ", arguments.Where(argument => argument.Mode != RoutineArgument.Table).Select(argument => argument.ToSql()))})",
        };
        if (!isProcedure)
        {
            lines.Add(arguments.Any(argument => argument.Mode == RoutineArgument.Table)
                ? $"RETURNS TABLE ({string.Join(", ", arguments.Where(argument => argument.Mode == RoutineArgument.Table).Select(argument => argument.ToSql()))})"
                : $"RETURNS {(routine.Get(ReturnsSet) ? "SETOF " : "")}{routine.Get(Returns)}");
        }

        lines.Add($"LANGUAGE {SqlIdentifier.Quote(routine.Get(Language)!)}");
        if (routine.Get(Transforms) is { IsEmpty: false } transforms)
        {
            lines.Add($"TRANSFORM {string.Join(", ", transforms.Select(type => $"FOR TYPE {type}"))}");
        }

        if (routine.Get(IsWindow))
        {
            lines.Add("WINDOW");
        }

        lines.AddRange(AttributesOf(routine).Where(attribute => !attribute.IsDefault).Select(attribute => attribute.Sql));
        lines.AddRange(RoutineSettings.ToSql(routine.Get(Settings)).Select(setting => $"SET {setting}"));
        lines.Add(BodyToSql(routine));
        return string.Join("\n", lines);
    }

    /// <summary>What <c>ALTER FUNCTION</c> can change, except the settings.</summary>
    public static IEnumerable<(ElementProperty Property, string Sql, bool IsDefault)> AttributesOf(Element routine)
    {
        yield return (Volatility, routine.Get(Volatility)?.ToUpperInvariant() ?? "VOLATILE", routine.Get(Volatility) is null);
        yield return (IsStrict, routine.Get(IsStrict) ? "STRICT" : "CALLED ON NULL INPUT", !routine.Get(IsStrict));
        yield return (IsSecurityDefiner, routine.Get(IsSecurityDefiner) ? "SECURITY DEFINER" : "SECURITY INVOKER", !routine.Get(IsSecurityDefiner));
        yield return (IsLeakproof, routine.Get(IsLeakproof) ? "LEAKPROOF" : "NOT LEAKPROOF", !routine.Get(IsLeakproof));
        yield return (Parallel, $"PARALLEL {routine.Get(Parallel)?.ToUpperInvariant() ?? "UNSAFE"}", routine.Get(Parallel) is null);
        yield return (Cost, $"COST {routine.Get(Cost) ?? DefaultCostOf(routine.Get(Language))}", routine.Get(Cost) is null);
        yield return (Rows, $"ROWS {routine.Get(Rows) ?? "1000"}", routine.Get(Rows) is null);
        yield return (Support, $"SUPPORT {(routine.Get(Support) is { } support ? QualifiedName.Parse(support).ToSql() : "-")}", routine.Get(Support) is null);
    }

    private static string BodyToSql(Element routine) => routine.Get(SqlBody) is { } sql ? sql
        : routine.Get(Library) is { } library ? $"AS {SqlLiteral.Quote(library)}, {SqlLiteral.Quote(routine.Get(Body))}"
        : $"AS {SqlLiteral.DollarQuote(routine.Get(Body) ?? "")}";
}
