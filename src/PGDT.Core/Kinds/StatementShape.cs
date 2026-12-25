using System.Collections.Immutable;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Core.Kinds;

/// <summary>
/// The type of a statement, and the type of object when the same statement exists for several, such as
/// <c>COMMENT ON TABLE</c> and <c>COMMENT ON VIEW</c>. <c>ALTER TABLE</c> has one shape for each thing it does.
/// </summary>
public readonly record struct StatementShape
{
    private StatementShape(Type node, ObjectType objectType, AlterTableType command = AlterTableType.Undefined)
    {
        Node = node;
        ObjectType = objectType;
        Command = command;
    }

    /// <summary>The class of the parse tree.</summary>
    public Type Node { get; }

    /// <summary>The type of object, or <see cref="ObjectType.Undefined"/>.</summary>
    public ObjectType ObjectType { get; }

    /// <summary>What <c>ALTER TABLE</c> does, or <see cref="AlterTableType.Undefined"/> for another statement.</summary>
    public AlterTableType Command { get; }

    /// <summary>Statements of a class, for example <c>StatementShape.Of&lt;CreateStmt&gt;()</c>.</summary>
    public static StatementShape Of<T>(ObjectType objectType = ObjectType.Undefined)
        where T : Google.Protobuf.IMessage<T> => new(typeof(T), objectType);

    /// <summary>One thing that <c>ALTER TABLE</c>, or the same statement for another type of object, can do.</summary>
    /// <remarks>
    /// PostgreSQL accepts <c>ALTER TABLE</c> for views, sequences and indexes too, so the type of object is only what
    /// the script says.
    /// </remarks>
    public static StatementShape OfAlterTable(ObjectType objectType, AlterTableType command) =>
        new(typeof(AlterTableStmt), objectType, command);

    /// <summary>The shapes of a statement: one, except for <c>ALTER TABLE</c>.</summary>
    public static ImmutableArray<StatementShape> Of(ParsedStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        return statement.Statement is AlterTableStmt alterTable
            ? [.. alterTable.Cmds.Select(node => OfAlterTable(alterTable.Objtype, node.AlterTableCmd.Subtype)).Distinct()]
            : [Single(statement)];
    }

    /// <inheritdoc />
    public override string ToString() => string.Join(' ', new[]
    {
        Node.Name,
        ObjectType == ObjectType.Undefined ? null : ObjectType.ToString(),
        Command == AlterTableType.Undefined ? null : Command.ToString(),
    }.OfType<string>());

    private static StatementShape Single(ParsedStatement statement) =>
        new(statement.Statement.GetType(), statement.Statement switch
        {
            AlterFunctionStmt alter => alter.Objtype,
            AlterObjectDependsStmt alter => alter.ObjectType,
            AlterObjectSchemaStmt alter => alter.ObjectType,
            AlterOwnerStmt alter => alter.ObjectType,
            CommentStmt comment => comment.Objtype,
            CreateFunctionStmt create => create.IsProcedure ? ObjectType.ObjectProcedure : ObjectType.ObjectFunction,
            CreateTableAsStmt create => create.Objtype,
            DefineStmt define => define.Kind,
            DropStmt drop => drop.RemoveType,
            GrantStmt grant => grant.Objtype,
            RenameStmt rename => rename.RenameType,
            SecLabelStmt label => label.Objtype,
            _ => ObjectType.Undefined,
        });
}
