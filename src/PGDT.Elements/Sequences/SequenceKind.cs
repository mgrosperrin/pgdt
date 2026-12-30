using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Security;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Sequences;

/// <summary>
/// A sequence, without its current value, which is data. The one of an identity column is not an element: the column has
/// its options.
/// </summary>
public sealed class SequenceKind : IStatementBinder, IReferenceResolver, ICatalogReader, IElementPlanner, IElementKind, IElementRenamer
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "sequence";

    // Only what is not the default is stored, so that a sequence that says nothing is not different from one that says it.
    /// <summary>The type, when it is not <c>bigint</c>.</summary>
    public static readonly ElementProperty<string?> Type = ElementProperty.Text("type", SequenceMessages.SequencePropertyType());

    /// <summary>The step, when it is not 1.</summary>
    public static readonly ElementProperty<long?> Increment = ElementProperty.Number("increment", SequenceMessages.SequencePropertyIncrement());

    /// <summary>The lowest value, when it is not the default one of the type and the direction.</summary>
    public static readonly ElementProperty<long?> Minimum = ElementProperty.Number("minimum", SequenceMessages.SequencePropertyMinimum());

    /// <summary>The highest value, when it is not the default one of the type and the direction.</summary>
    public static readonly ElementProperty<long?> Maximum = ElementProperty.Number("maximum", SequenceMessages.SequencePropertyMaximum());

    /// <summary>The first value, when it is not the lowest one, or the highest one for a sequence that counts down.</summary>
    public static readonly ElementProperty<long?> Start = ElementProperty.Number("start", SequenceMessages.SequencePropertyStart());

    /// <summary>How many values a session takes at once, when it is not 1.</summary>
    public static readonly ElementProperty<long?> Cache = ElementProperty.Number("cache", SequenceMessages.SequencePropertyCache());

    /// <summary>Whether it starts again after the last value.</summary>
    public static readonly ElementProperty<bool> IsCycle = ElementProperty.Flag("isCycle", SequenceMessages.SequencePropertyCycle());

    /// <summary>The column that the sequence disappears with.</summary>
    public static readonly ElementProperty<ElementId?> OwnedBy = ElementProperty.Reference("ownedBy", SequenceMessages.SequencePropertyOwnedBy());

    /// <summary>PGDT2009: <c>OWNED BY</c> names something else than a column of a table in the same schema.</summary>
    public static readonly DiagnosticDescriptor WrongOwner = new("PGDT2009", DiagnosticSeverity.Error);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => SequenceMessages.SequenceDisplayName();

    /// <inheritdoc />
    public string NameScope => TableKind.RelationScope;

    /// <summary>
    /// A sequence is not a type, but PostgreSQL refuses to create one with the name of a type. It accepts the contrary:
    /// PGDT refuses both, because the order would then matter for ever.
    /// </summary>
    public IEnumerable<TakenName> GetOtherNames(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return [new(TypeNames.Scope, element.Id.Name)];
    }

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Type, Increment, Minimum, Maximum, Start, Cache, IsCycle, OwnedBy];

    /// <inheritdoc />
    public string DocumentationPage => "objects/sequences.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<CreateSeqStmt>(), StatementShape.Of<CommentStmt>(ObjectType.ObjectSequence)];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(SequenceKind), "sequences.sql", (row, context) =>
        {
            var id = new ElementId(KindId, new(row.GetString(2), row.GetString(3)));
            var sequence = context.Define(id, new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)));
            Set(sequence, new(row.GetString(4), row.GetInt64(5), row.GetInt64(6), row.GetInt64(7), row.GetInt64(8), row.GetInt64(9), row.GetBoolean(10)));
            sequence.Set(OwnedBy, row.IsDBNull(11) ? null : ColumnKind.IdOf(new(row.GetString(11), row.GetString(12)), row.GetString(13)));
            sequence.Comment = row.IsDBNull(14) ? null : row.GetString(14);
        }),
    ];

    /// <summary>
    /// Always <see langword="false"/>: the plan creates the sequence of a <c>serial</c> column by itself, with the name of
    /// the project.
    /// </summary>
    public bool IsAsCreated(Element element) => false;

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        if (statement.Statement is CommentStmt comment)
        {
            context.Supplement(new(NameScope, new([.. comment.Object.List.Items.Select(item => item.String.Sval)])) { Kind = KindId }, statement.GetNameSpanAfter("SEQUENCE"))
                .Comment = comment.Comment;
            return;
        }

        var create = (CreateSeqStmt)statement.Statement;
        UnsupportedClause.CheckPersistence(create.Sequence, statement, context);
        var options = StatementOptions.Read(create.Options, statement, context);
        var sequence = context.Define(
            new(KindId, context.QualifyNew(create.Sequence.Schemaname, create.Sequence.Relname)), statement.GetNameSpan(create.Sequence.Location) ?? statement.Span);
        Set(sequence, SequenceOptions.Read(options, null, statement, context));
        if (options.TryGetValue("owned_by", out var owner) && owner.Arg.List.Items is var parts && parts is not [{ String.Sval: "none" }])
        {
            // As written until all tables are known.
            sequence.Set(OwnedBy, new(ColumnKind.KindId, new([.. parts.Select(part => part.String.Sval)])));
        }
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        if (element.Get(OwnedBy) is not { } written)
        {
            return;
        }

        var table = written.Name.Qualifier is { } name ? context.Find(name, NameScope).FirstOrDefault() : null;
        var column = table?.Kind == TableKind.KindId ? context.Symbols.Find(ColumnKind.IdOf(table.Name, written.Name.Name)) : null;
        if (column is null || table!.Name.Qualifier != element.Id.Name.Qualifier)
        {
            context.Diagnostics.Add(new(WrongOwner, element.Origin, SequenceMessages.PGDT2009(element.Id, written.Name)));
            element.Set(OwnedBy, null);
            return;
        }

        // The column brought it here, but needs it to exist before: it is an element like any other from now on.
        if (column.Id.Equals(element.ImpliedBy))
        {
            element.ImpliedBy = null;
        }

        // The default of the column can use the sequence, so the plan says OWNED BY at the end.
        element.Set(OwnedBy, column.Id);
        context.AddDependency(element.Id, column.Id, DependencyKind.Automatic, isBreakable: true, location: element.Origin);
    }

    /// <inheritdoc />
    public bool HasGeneratedName(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var name = element.Id.Name.Name;

        // PostgreSQL adds a number when the name is taken.
        var label = "seq" + name[name.TrimEnd("0123456789".ToCharArray()).Length..];
        return element.Get(OwnedBy) is { } column && name == GeneratedName.Make(column.Name.Qualifier!.Name, column.Name.Name, label);
    }

    /// <inheritdoc />
    public bool FollowsOwner => true;

    /// <summary>A sequence goes with the table that owns it, and only with it.</summary>
    public bool CanMove(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Get(OwnedBy) is null;
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER SEQUENCE {element.Id.Name.ToSql()} RENAME TO {SqlIdentifier.Quote(newId.Name.Name)}", SequenceMessages.PlanRenameSequence(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Move(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER SEQUENCE {element.Id.Name.ToSql()} SET SCHEMA {SqlIdentifier.Quote(newId.Name.Parts[0])}", SequenceMessages.PlanMoveSequence(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        var id = difference.Id;
        var name = id.Name.ToSql();
        if (difference.Kind == DifferenceKind.Drop)
        {
            yield return new(id, OperationKind.Drop, $"DROP SEQUENCE {name}", SequenceMessages.PlanDropSequence(id));
            yield break;
        }

        var sequence = difference.Source!;
        var options = OptionsOf(sequence);
        if (difference.Kind == DifferenceKind.Create)
        {
            yield return new(id, OperationKind.Create, string.Join(' ', options.ToSql(hasType: true).Prepend($"CREATE SEQUENCE {name}")) + (context.IsDefinition && sequence.Get(OwnedBy) is { } owned ? $" OWNED BY {owned.Name.ToSql()}" : ""), SequenceMessages.PlanCreateSequence(id));
        }

        if (difference.Kind == DifferenceKind.Alter && Properties.Any(property => property != OwnedBy && difference.Find(property) is not null))
        {
            // The type first: PostgreSQL would otherwise adapt the limits to it.
            // The value that it had cannot be right any more when the two ranges have nothing in common.
            var previous = OptionsOf(difference.Target!);
            var restart = previous.Maximum < options.Minimum || previous.Minimum > options.Maximum ? " RESTART" : "";
            yield return new(id, OperationKind.Alter, $"ALTER SEQUENCE {name} AS {options.Type} {options.ToFullSql()}{restart}", SequenceMessages.PlanAlterSequence(id));
        }

        // The column that had it can go, and would take it away. The one that gets it can be new.
        if (difference.Kind != DifferenceKind.Create && difference.Find(OwnedBy) is not null && difference.Target!.Get(OwnedBy) is not null)
        {
            yield return new(id, OperationKind.Alter, $"ALTER SEQUENCE {difference.Target.Id.Name.ToSql()} OWNED BY NONE", SequenceMessages.PlanFreeSequence(id)) { Phase = OperationPhase.Early };
        }

        if (!context.IsDefinition && sequence.Get(OwnedBy) is { } column && (difference.Kind == DifferenceKind.Create || difference.Find(OwnedBy) is not null))
        {
            // PostgreSQL refuses it when they do not have the same owner, and then changes both together.
            var table = column.Name.Qualifier!;
            if ((context.Source.Find(TableKind.IdOf(table))?.Get(OwnerFacet.Owner) ?? context.Target.Find(TableKind.IdOf(table))?.Get(OwnerFacet.Owner)) is { } owner)
            {
                yield return OwnerFacet.Give(id, owner) with { Phase = OperationPhase.Late };
            }

            yield return new(id, OperationKind.Alter, $"ALTER SEQUENCE {name} OWNED BY {column.Name.ToSql()}", SequenceMessages.PlanOwnSequence(id, column)) { Phase = OperationPhase.Late };
        }

        if (difference.Kind == DifferenceKind.Create ? sequence.Comment is not null : difference.Find(ElementProperty.Comment) is not null)
        {
            yield return new(id, OperationKind.Alter, $"COMMENT ON SEQUENCE {name} IS {SqlLiteral.Quote(sequence.Comment)}", SequenceMessages.PlanCommentSequence(id));
        }
    }

    /// <summary>Gives an element the options that are not the default ones.</summary>
    internal static ElementBuilder Set(ElementBuilder sequence, SequenceOptions options)
    {
        var defaults = SequenceOptions.Default(options.Type, options.Increment);
        var start = options.Increment > 0 ? options.Minimum : options.Maximum;
        return sequence
            .Set(Type, options.Type == SequenceOptions.DefaultType ? null : options.Type)
            .Set(Increment, options.Increment == 1 ? null : options.Increment)
            .Set(Minimum, options.Minimum == defaults.Minimum ? null : options.Minimum)
            .Set(Maximum, options.Maximum == defaults.Maximum ? null : options.Maximum)
            .Set(Start, options.Start == start ? null : options.Start)
            .Set(Cache, options.Cache == 1 ? null : options.Cache)
            .Set(IsCycle, options.IsCycle);
    }

    private static SequenceOptions OptionsOf(Element sequence)
    {
        var defaults = SequenceOptions.Default(sequence.Get(Type) ?? SequenceOptions.DefaultType, sequence.Get(Increment) ?? 1);
        var (minimum, maximum) = (sequence.Get(Minimum) ?? defaults.Minimum, sequence.Get(Maximum) ?? defaults.Maximum);
        return defaults with
        {
            Minimum = minimum,
            Maximum = maximum,
            Start = sequence.Get(Start) ?? (defaults.Increment > 0 ? minimum : maximum),
            Cache = sequence.Get(Cache) ?? 1,
            IsCycle = sequence.Get(IsCycle),
        };
    }
}
