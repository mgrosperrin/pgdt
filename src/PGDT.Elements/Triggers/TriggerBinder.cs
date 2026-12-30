using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Elements.Expressions;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Triggers;

/// <summary>Reads the statements about triggers.</summary>
internal static class TriggerBinder
{
    // How PostgreSQL writes them in one number.
    private const int BeforeBit = 2, InsertBit = 4, DeleteBit = 8, UpdateBit = 16, TruncateBit = 32, InsteadOfBit = 64;

    /// <summary>What each command of <c>ALTER TABLE</c> means for a trigger.</summary>
    public static ImmutableDictionary<AlterTableType, string?> States { get; } = ImmutableDictionary.CreateRange<AlterTableType, string?>(
    [
        new(AlterTableType.AtEnableTrig, null), new(AlterTableType.AtDisableTrig, TriggerKind.Disabled),
        new(AlterTableType.AtEnableReplicaTrig, TriggerKind.Replica), new(AlterTableType.AtEnableAlwaysTrig, TriggerKind.Always),
    ]);

    /// <summary>Reads one statement.</summary>
    public static void Bind(ParsedStatement statement, BindingContext context)
    {
        switch (statement.Statement)
        {
            case CommentStmt comment:
                ImmutableArray<string> parts = [.. comment.Object.List.Items.Select(item => item.String.Sval)];
                context.Supplement(new(TriggerKind.KindId, new(parts[^1]), Parent: new(TableKind.RelationScope, new(parts[..^1]))), statement.GetNameSpanAfter("TRIGGER"))
                    .Comment = comment.Comment;
                break;
            case AlterTableStmt alter:
                foreach (var command in alter.Cmds.Select(node => node.AlterTableCmd))
                {
                    if (States.TryGetValue(command.Subtype, out var state))
                    {
                        var target = new ElementTarget(TriggerKind.KindId, new(command.Name), Parent: new(TableKind.RelationScope, NameOf(alter.Relation)) { Kind = TableKind.KindId });
                        context.Supplement(target, statement.GetNameSpan(alter.Relation.Location) ?? statement.Span).Set(TriggerKind.State, state).Set(TriggerKind.IsStateAlone, !alter.Relation.Inh);
                    }
                }

                break;
            case CreateTrigStmt create:
                var table = NameOf(create.Relation);
                var trigger = context.DefineChild(new ElementTarget(TableKind.RelationScope, table), TriggerKind.KindId, create.Trigname, statement.GetNameSpanAfter("TRIGGER"));
                Read(trigger, table, create);
                ScriptPlaces.Record(trigger, TriggerKind.Condition.Name, create.WhenClause?.Unwrap(), statement);
                TriggerRules.CheckClauses(trigger, create, context);
                break;
        }
    }

    /// <summary>Reads the definition of a trigger, from a script or from a database.</summary>
    /// <param name="trigger">Receives it.</param>
    /// <param name="table">The name of its table.</param>
    /// <param name="create">The definition.</param>
    public static void Read(ElementBuilder trigger, QualifiedName table, CreateTrigStmt create)
    {
        ImmutableArray<(int Bit, string Name)> events = [(InsertBit, TriggerKind.Insert), (DeleteBit, TriggerKind.Delete), (UpdateBit, TriggerKind.Update), (TruncateBit, TriggerKind.Truncate)];
        var transitions = create.TransitionRels.Select(node => node.TriggerTransition).Where(item => item.IsTable).ToList();
        trigger.Set(TriggerKind.Timing, (create.Timing & InsteadOfBit) != 0 ? TriggerKind.InsteadOf : (create.Timing & BeforeBit) != 0 ? TriggerKind.Before : TriggerKind.After)
            .Set(TriggerKind.Events, [.. events.Where(item => (create.Events & item.Bit) != 0).Select(item => item.Name)])
            .Set(TriggerKind.Columns, ConstraintKind.ColumnsOf(table, create.Columns.Select(node => node.String.Sval).Distinct().Order(StringComparer.Ordinal)))
            .Set(TriggerKind.IsForEachRow, create.Row)
            .Set(TriggerKind.Condition, create.WhenClause?.Unwrap() is { } condition ? PostgresSqlParser.Instance.Deparse(condition) : null)
            .Set(TriggerKind.OldTable, transitions.Find(item => !item.IsNew)?.Name)
            .Set(TriggerKind.NewTable, transitions.Find(item => item.IsNew)?.Name)
            .Set(TriggerKind.Function, new QualifiedName([.. create.Funcname.Select(part => part.String.Sval)]).ToString())
            .Set(TriggerKind.Arguments, [.. create.Args.Select(argument => argument.String.Sval)])
            .Set(TriggerKind.IsConstraint, create.Isconstraint)
            .Set(TriggerKind.IsDeferrable, create.Deferrable)
            .Set(TriggerKind.IsInitiallyDeferred, create.Initdeferred)
            .Set(TriggerKind.WrittenReference, create.Constrrel is { } other ? NameOf(other).ToString() : null);
    }

    private static QualifiedName NameOf(RangeVar relation) => relation.Schemaname.Length == 0 ? new(relation.Relname) : new(relation.Schemaname, relation.Relname);
}
