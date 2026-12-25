using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Security;

/// <summary>Whether a table uses its policies: <c>ALTER TABLE ... ENABLE ROW LEVEL SECURITY</c> and <c>FORCE</c>.</summary>
public sealed class RowSecurityFacet : IElementFacet, IStatementBinder, ICatalogReader, IElementPlanner
{
    /// <summary>Whether a role only sees and writes the rows that the policies accept.</summary>
    public static readonly ElementProperty<bool> IsEnabled = ElementProperty.Flag("rowSecurity", SecurityMessages.PropertyRowSecurity());

    /// <summary>Whether this is also so for the owner of the table.</summary>
    public static readonly ElementProperty<bool> IsForced = ElementProperty.Flag("forceRowSecurity", SecurityMessages.PropertyForceRowSecurity());

    private static readonly ImmutableDictionary<AlterTableType, (ElementProperty<bool> Property, bool Value)> Commands = ImmutableDictionary.CreateRange<AlterTableType, (ElementProperty<bool>, bool)>(
    [
        new(AlterTableType.AtEnableRowSecurity, (IsEnabled, true)), new(AlterTableType.AtDisableRowSecurity, (IsEnabled, false)),
        new(AlterTableType.AtForceRowSecurity, (IsForced, true)), new(AlterTableType.AtNoForceRowSecurity, (IsForced, false)),
    ]);

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [IsEnabled, IsForced];

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [.. Commands.Keys.Select(command => StatementShape.OfAlterTable(ObjectType.ObjectTable, command))];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(RowSecurityFacet), "row-security.sql", (row, context) =>
            context.Find(new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))?.Set(IsEnabled, row.GetBoolean(2)).Set(IsForced, row.GetBoolean(3))),
    ];

    /// <inheritdoc />
    public bool AppliesTo(IElementKind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return kind.Id == TableKind.KindId;
    }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var alter = (AlterTableStmt)statement.Statement;
        var table = alter.Relation;
        foreach (var command in alter.Cmds.Select(node => node.AlterTableCmd))
        {
            if (Commands.TryGetValue(command.Subtype, out var change))
            {
                context.Supplement(new(TableKind.RelationScope, table.Schemaname.Length == 0 ? new(table.Relname) : new(table.Schemaname, table.Relname)) { Kind = TableKind.KindId }, statement.GetNameSpan(table.Location) ?? statement.Span)
                    .Set(change.Property, change.Value);
            }
        }
    }

    /// <summary>The table hides its rows before its policies show some of them.</summary>
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        if (difference.Source is not { } table)
        {
            yield break;
        }

        foreach (var (property, words) in new[] { (IsEnabled, (On: "ENABLE", Off: "DISABLE")), (IsForced, (On: "FORCE", Off: "NO FORCE")) })
        {
            var isOn = table.Get(property);
            if (difference.Kind == DifferenceKind.Create ? isOn : difference.Find(property) is not null)
            {
                var action = isOn ? words.On : words.Off;
                yield return new(table.Id, OperationKind.Alter, $"ALTER TABLE {table.Id.Name.ToSql()} {action} ROW LEVEL SECURITY", SecurityMessages.PlanSetRowSecurity(action, table.Id)) { Protects = table.Id };
            }
        }
    }
}
