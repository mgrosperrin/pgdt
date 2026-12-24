using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Core.Kinds;

/// <summary>
/// The type of a statement, and the type of object when the same statement exists for several, such as
/// <c>COMMENT ON TABLE</c> and <c>COMMENT ON VIEW</c>.
/// </summary>
public readonly record struct StatementShape
{
    private StatementShape(Type node, ObjectType objectType)
    {
        Node = node;
        ObjectType = objectType;
    }

    /// <summary>The class of the parse tree.</summary>
    public Type Node { get; }

    /// <summary>The type of object, or <see cref="ObjectType.Undefined"/>.</summary>
    public ObjectType ObjectType { get; }

    /// <summary>Statements of a class, for example <c>StatementShape.Of&lt;CreateStmt&gt;()</c>.</summary>
    public static StatementShape Of<T>(ObjectType objectType = ObjectType.Undefined)
        where T : Google.Protobuf.IMessage<T> => new(typeof(T), objectType);

    /// <summary>The kind of a statement.</summary>
    public static StatementShape Of(ParsedStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        return new(statement.Statement.GetType(), statement.Statement switch
        {
            AlterFunctionStmt alter => alter.Objtype,
            AlterObjectDependsStmt alter => alter.ObjectType,
            AlterObjectSchemaStmt alter => alter.ObjectType,
            AlterOwnerStmt alter => alter.ObjectType,
            AlterTableStmt alter => alter.Objtype,
            CommentStmt comment => comment.Objtype,
            DefineStmt define => define.Kind,
            DropStmt drop => drop.RemoveType,
            GrantStmt grant => grant.Objtype,
            RenameStmt rename => rename.RenameType,
            SecLabelStmt label => label.Objtype,
            _ => ObjectType.Undefined,
        });
    }

    /// <inheritdoc />
    public override string ToString() => ObjectType == ObjectType.Undefined ? Node.Name : $"{Node.Name} {ObjectType}";
}
