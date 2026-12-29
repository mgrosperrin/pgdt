using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PgSqlParser;

namespace PGDT.Elements.Routines;

/// <summary>A procedure. <see cref="FunctionKind"/> reads those of a database.</summary>
public sealed class ProcedureKind() : RoutineKind(KindId)
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "procedure";

    /// <inheritdoc />
    public override Message DisplayName => RoutineMessages.ProcedureDisplayName();

    /// <inheritdoc />
    public override ImmutableArray<StatementShape> Statements => [StatementShape.Of<CreateFunctionStmt>(ObjectType.ObjectProcedure), StatementShape.Of<CommentStmt>(ObjectType.ObjectProcedure)];
}
