using System.Collections.Immutable;
using System.Data.Common;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PgSqlParser;

namespace PGDT.Elements.Routines;

/// <summary>A function.</summary>
public sealed class FunctionKind() : RoutineKind(KindId), ICatalogReader
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "function";

    /// <inheritdoc />
    public override Message DisplayName => RoutineMessages.FunctionDisplayName();

    /// <inheritdoc />
    public override ImmutableArray<StatementShape> Statements =>
        [StatementShape.Of<CreateFunctionStmt>(ObjectType.ObjectFunction), StatementShape.Of<CommentStmt>(ObjectType.ObjectFunction), StatementShape.Of<CommentStmt>(ObjectType.ObjectRoutine)];

    /// <summary>Reads the functions and the procedures.</summary>
    public ImmutableArray<CatalogQuery> Queries { get; } = [CatalogQuery.FromFile(typeof(FunctionKind), "routines.sql", Read)];

    private static void Read(DbDataReader row, CatalogReadContext context)
    {
        var modes = row.GetFieldValue<string[]>(6);
        var names = row.GetFieldValue<string[]>(7);
        var types = row.IsDBNull(5) ? [] : row.GetFieldValue<string[]>(5);
        var defaults = row.IsDBNull(8) ? [] : row.GetFieldValue<string[]>(8);
        ImmutableArray<RoutineArgument> arguments = [.. types.Select((type, index) => new RoutineArgument(
            names.ElementAtOrDefault(index) is { Length: > 0 } name ? name : null, RoutineDefinition.WithoutLength(type),
            index < modes.Length ? RoutineArgument.ModeOf(modes[index][0]) : RoutineArgument.In, defaults[index].Length == 0 ? null : defaults[index]))];
        var kind = row.GetChar(4);
        var language = row.GetString(11);
        var routine = context.Define(
                new ElementId(kind == 'p' ? ProcedureKind.KindId : KindId, new(row.GetString(2), row.GetString(3)), RoutineDefinition.SignatureOf(arguments)),
                new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
            .Set(RoutineDefinition.Arguments, RoutineArgument.ToValue(arguments))
            .Set(RoutineDefinition.Returns, row.IsDBNull(9) ? null : RoutineDefinition.WithoutLength(row.GetString(9)))
            .Set(RoutineDefinition.ReturnsSet, row.GetBoolean(10))
            .Set(RoutineDefinition.Language, language)
            .Set(RoutineDefinition.Library, row.IsDBNull(13) ? null : row.GetString(13))
            .Set(RoutineDefinition.IsWindow, kind == 'w')
            .Set(RoutineDefinition.Volatility, row.GetChar(15) switch { 'i' => "immutable", 's' => "stable", _ => null })
            .Set(RoutineDefinition.IsStrict, row.GetBoolean(16))
            .Set(RoutineDefinition.IsSecurityDefiner, row.GetBoolean(17))
            .Set(RoutineDefinition.IsLeakproof, row.GetBoolean(18))
            .Set(RoutineDefinition.Parallel, row.GetChar(19) switch { 's' => "safe", 'r' => "restricted", _ => null })
            .Set(RoutineDefinition.Cost, Unless(row.GetFloat(20), RoutineDefinition.DefaultCostOf(language)))
            .Set(RoutineDefinition.Rows, row.GetBoolean(10) ? Unless(row.GetFloat(21), "1000") : null)
            .Set(RoutineDefinition.Support, row.IsDBNull(22) ? null : new QualifiedName(row.GetString(22), row.GetString(23)).ToString())
            .Set(RoutineDefinition.Transforms, [.. row.GetFieldValue<string[]>(24).Select(RoutineDefinition.WithoutLength)])
            .Set(RoutineDefinition.Settings, RoutineSettings.Read(row.GetFieldValue<string[]>(25)));
        routine.Comment = row.IsDBNull(26) ? null : row.GetString(26);
        if (row.IsDBNull(14))
        {
            routine.Set(RoutineDefinition.Body, RoutineBody.WithLineFeeds(row.GetString(12))).Set(RoutineDefinition.IsBodyUnread, true);
        }
        else
        {
            // The same layout as a script, when the parser can read it.
            var written = row.GetString(14);
            routine.Set(RoutineDefinition.SqlBody, RoutineBody.Parse(written) is { IsEmpty: false } statements ? RoutineBody.ToSql(statements) : written);
        }
    }

    private static string? Unless(float number, string usual) =>
        RoutineDefinition.NumberOf(number.ToString("R", System.Globalization.CultureInfo.InvariantCulture)) is var text && text == usual ? null : text;
}
