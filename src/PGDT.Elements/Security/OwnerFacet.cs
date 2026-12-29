using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Aggregates;
using PGDT.Elements.Collations;
using PGDT.Elements.EventTriggers;
using PGDT.Elements.Routines;
using PGDT.Elements.Schemas;
using PGDT.Elements.Sequences;
using PGDT.Elements.Statistics;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
using PGDT.Elements.Views;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Security;

/// <summary>The role that owns an object: <c>ALTER ... OWNER TO</c>, or <c>AUTHORIZATION</c> for a schema.</summary>
public sealed class OwnerFacet : IElementFacet, IStatementBinder, IElementValidator, ICatalogReader, IElementPlanner
{
    /// <summary>The name of the role. A project that does not say it leaves the owner alone (ADR 0004).</summary>
    public static readonly ElementProperty<string?> Owner =
        ElementProperty.Text("owner", SecurityMessages.PropertyOwner(), PropertyComparison.Exact, PropertyAbsence.Unmanaged);

    /// <summary>PGDT2073: an owner for a sequence that belongs to a column.</summary>
    public static readonly DiagnosticDescriptor OwnedSequence = new("PGDT2073", DiagnosticSeverity.Error);

    // The kind that a statement accepts. ALTER TABLE is for all that has rows, and ALTER TYPE for domains too.
    private static readonly ImmutableDictionary<ObjectType, string?> RelationTypes = ImmutableDictionary.CreateRange<ObjectType, string?>(
    [
        new(ObjectType.ObjectTable, null), new(ObjectType.ObjectView, ViewKind.KindId),
        new(ObjectType.ObjectMatview, MaterializedViewKind.KindId), new(ObjectType.ObjectSequence, SequenceKind.KindId),
    ]);

    private static readonly ImmutableDictionary<ObjectType, string?> OtherTypes = ImmutableDictionary.CreateRange<ObjectType, string?>(
    [
        new(ObjectType.ObjectSchema, SchemaKind.KindId), new(ObjectType.ObjectType, null), new(ObjectType.ObjectDomain, DomainKind.KindId),
        new(ObjectType.ObjectFunction, FunctionKind.KindId), new(ObjectType.ObjectProcedure, ProcedureKind.KindId), new(ObjectType.ObjectRoutine, null),
        new(ObjectType.ObjectCollation, CollationKind.KindId), new(ObjectType.ObjectAggregate, AggregateKind.KindId),
        new(ObjectType.ObjectEventTrigger, EventTriggerKind.KindId), new(ObjectType.ObjectStatisticExt, StatisticsKind.KindId),
    ]);

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Owner];

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements =>
    [
        .. RelationTypes.Keys.Select(type => StatementShape.OfAlterTable(type, AlterTableType.AtChangeOwner)),
        .. OtherTypes.Keys.Select(StatementShape.Of<AlterOwnerStmt>),
    ];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(OwnerFacet), "owners.sql", (row, context) =>
            context.Find(new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))?.Set(Owner, row.GetString(2))),
    ];

    /// <inheritdoc />
    public bool AppliesTo(IElementKind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return SecuredKind.All.GetValueOrDefault(kind.Id) is { OwnerWord.Length: > 0 };
    }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        if (statement.Statement is AlterTableStmt alter)
        {
            var target = new ElementTarget(TableKind.RelationScope, NameOf(alter.Relation)) { Kind = RelationTypes[alter.Objtype] };
            foreach (var command in alter.Cmds.Select(node => node.AlterTableCmd).Where(command => command.Subtype == AlterTableType.AtChangeOwner))
            {
                context.Supplement(target, statement.GetNameSpan(alter.Relation.Location) ?? statement.Span)
                    .Set(Owner, RoleNames.Read(command.Newowner, acceptsPublic: false, statement, context));
            }

            return;
        }

        var other = (AlterOwnerStmt)statement.Statement;
        var name = other.Object;
        var kind = OtherTypes[other.ObjectType];
        context.Supplement(
            name.ObjectWithArgs is { } routine ? RoutineBinder.TargetOf(routine, kind)
                : name.String is { } alone ? new(kind!, new(alone.Sval))
                : new(kind is CollationKind.KindId or StatisticsKind.KindId ? kind : TypeNames.Scope, new([.. name.List.Items.Select(item => item.String.Sval)])) { Kind = kind },
            statement.GetNameSpanAfter(WordOf(other.ObjectType)))
            .Set(Owner, RoleNames.Read(other.Newowner, acceptsPublic: false, statement, context));
    }

    /// <inheritdoc />
    public void Validate(Element element, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        if (element.Get(Owner) is not null && element.Id.Kind == SequenceKind.KindId && element.Get(SequenceKind.OwnedBy) is { } column)
        {
            context.Diagnostics.Add(new(OwnedSequence, element.Origin, SecurityMessages.PGDT2073(element.Id, column, column.Name.Qualifier!)));
        }
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);

        // CREATE SCHEMA says it.
        if (difference.Source?.Get(Owner) is { } owner && !(difference.Kind == DifferenceKind.Create && difference.Id.Kind == SchemaKind.KindId))
        {
            yield return Give(difference.Id, owner);
        }
    }

    /// <summary>Changes the owner of an object.</summary>
    internal static Operation Give(ElementId id, string owner) => new(
        id, OperationKind.Alter, $"ALTER {SecuredKind.All[id.Kind].OwnerWord} {SecuredKind.NameToSql(id)} OWNER TO {RoleNames.ToSql(owner)}", SecurityMessages.PlanSetOwner(owner, id))
    {
        Roles = [owner],
        Phase = id.Kind is EventTriggerKind.KindId or StatisticsKind.KindId ? OperationPhase.Late : OperationPhase.Main,
    };

    private static string WordOf(ObjectType type) => type switch
    {
        ObjectType.ObjectSchema => "SCHEMA",
        ObjectType.ObjectType => "TYPE",
        ObjectType.ObjectDomain => "DOMAIN",
        ObjectType.ObjectFunction => "FUNCTION",
        ObjectType.ObjectProcedure => "PROCEDURE",
        ObjectType.ObjectCollation => "COLLATION",
        ObjectType.ObjectAggregate => "AGGREGATE",
        ObjectType.ObjectEventTrigger => "TRIGGER",
        ObjectType.ObjectStatisticExt => "STATISTICS",
        _ => "ROUTINE",
    };

    private static QualifiedName NameOf(RangeVar relation) => relation.Schemaname.Length == 0 ? new(relation.Relname) : new(relation.Schemaname, relation.Relname);
}
