using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Compilation;

/// <summary>What a definition script may contain (ADR 0009). It says what the database is, not how to change it.</summary>
internal static class StatementRules
{
    private const string TemporaryPersistence = "t";

    /// <summary>The errors of the parser.</summary>
    public static IEnumerable<Diagnostic> CheckSyntax(ParsedScript script, string path) => script.Errors.Select(error =>
    {
        var location = SourceLocation.Create(path, script.Source, error.Span);
        var text = script.Source.GetText(error.Span);
        return error.Kind switch
        {
            SqlSyntaxErrorKind.NulCharacter => new Diagnostic(CompilationDiagnostics.NulCharacter, location, CompilationMessages.PGDT1002()),
            SqlSyntaxErrorKind.TooComplex => new(CompilationDiagnostics.TooComplex, location, CompilationMessages.PGDT1003()),
            _ when text.StartsWith('\\') => new(CompilationDiagnostics.PsqlCommand, location, CompilationMessages.PGDT1004(PsqlCommand(script, error.Span))),
            _ => new(CompilationDiagnostics.SyntaxError, location, CompilationMessages.PGDT1001(error.Detail)),
        };
    });

    /// <summary>The Diagnostic for a statement that the parser could read, and that it cannot write again.</summary>
    public static Diagnostic RejectAsTooComplex(ParsedStatement statement, string path) =>
        new(CompilationDiagnostics.TooComplex, Locate(statement, path), CompilationMessages.PGDT1003());

    /// <summary>The Diagnostic for a statement that no element kind may ever read, or <see langword="null"/>.</summary>
    public static Diagnostic? CheckStatement(ParsedStatement statement, string path)
    {
        return statement.Statement switch
        {
            _ when IsTemporary(statement) =>
                Report(CompilationDiagnostics.TemporaryObject, CompilationMessages.PGDT1008(StatementName.Of(statement))),
            SelectStmt { IntoClause: not null } =>
                Report(CompilationDiagnostics.TableFromQuery, CompilationMessages.PGDT1007("SELECT INTO")),
            CreateTableAsStmt { Objtype: ObjectType.ObjectTable } =>
                Report(CompilationDiagnostics.TableFromQuery, CompilationMessages.PGDT1007("CREATE TABLE AS")),
            DoStmt => Report(CompilationDiagnostics.DoBlock, CompilationMessages.PGDT1006()),
            TransactionStmt => Report(CompilationDiagnostics.TransactionControl, CompilationMessages.PGDT1010(StatementName.Of(statement))),
            VariableSetStmt set when set.Kind == VariableSetKind.VarResetAll || set.Name.Equals("search_path", StringComparison.OrdinalIgnoreCase) =>
                Report(CompilationDiagnostics.SetSearchPath, CompilationMessages.PGDT1011(StatementName.Of(statement))),
            VariableSetStmt set => Report(CompilationDiagnostics.IgnoredSetting, CompilationMessages.PGDT1012(set.Name)),
            _ when DefinesNothing(statement) =>
                Report(CompilationDiagnostics.NotADefinition, CompilationMessages.PGDT1005(StatementName.Of(statement))),
            DefineStmt { Kind: ObjectType.ObjectType } =>
                Report(CompilationDiagnostics.BaseType, CompilationMessages.PGDT1038(StatementName.Of(statement))),
            _ when IsAboutServer(statement) =>
                Report(CompilationDiagnostics.ServerObject, CompilationMessages.PGDT1009(StatementName.Of(statement))),
            DropStmt or DropSubscriptionStmt or DropUserMappingStmt =>
                Report(CompilationDiagnostics.Drop, CompilationMessages.PGDT1013(StatementName.Of(statement))),
            RenameStmt or AlterObjectSchemaStmt =>
                Report(CompilationDiagnostics.Rename, CompilationMessages.PGDT1014(StatementName.Of(statement))),
            _ => null,
        };

        Diagnostic Report(DiagnosticDescriptor descriptor, Core.Messages.Message message) => new(descriptor, Locate(statement, path), message);
    }

    /// <summary>The Diagnostic for a statement, or one command of <c>ALTER TABLE</c>, that no element kind reads.</summary>
    public static Diagnostic Reject(ParsedStatement statement, StatementShape shape, string path)
    {
        var name = StatementName.Of(statement);
        return CreateCanSay(statement, shape)
            ? new(CompilationDiagnostics.Alter, Locate(statement, path), CompilationMessages.PGDT1015(name, "CREATE" + name["ALTER".Length..]))
            : new(CompilationDiagnostics.Unsupported, Locate(statement, path), CompilationMessages.PGDT1016(name + StatementName.CommandOf(shape)));
    }

    /// <summary>The first word: a whole function underlined in an editor does not help.</summary>
    private static SourceLocation Locate(ParsedStatement statement, string path)
    {
        var tokens = statement.Script.Tokens;
        return SourceLocation.Create(path, statement.Script.Source, tokens[tokens.IndexAt(statement.Span.Start)].Span);
    }

    private static string PsqlCommand(ParsedScript script, TextSpan span)
    {
        var text = script.Source.Text.AsSpan(span.Start + 1);
        var length = text.IndexOfAnyExceptInRange('a', 'z');
        return $"\\{text[..(length < 0 ? text.Length : length)]}";
    }

    private static bool IsTemporary(ParsedStatement statement) => TemporaryPersistence == statement.Statement switch
    {
        CreateStmt create => create.Relation.Relpersistence,
        CreateSeqStmt create => create.Sequence.Relpersistence,
        CreateTableAsStmt create => create.Into.Rel.Relpersistence,
        SelectStmt select => select.IntoClause?.Rel.Relpersistence,
        ViewStmt create => create.View.Relpersistence,
        _ => null,
    };

    private static bool DefinesNothing(ParsedStatement statement) => statement.Statement is
        InsertStmt or UpdateStmt or DeleteStmt or MergeStmt or SelectStmt or CopyStmt or TruncateStmt
        or CallStmt or CheckPointStmt or ClosePortalStmt or ClusterStmt or ConstraintsSetStmt or DeallocateStmt or DeclareCursorStmt
        or DiscardStmt or ExecuteStmt or ExplainStmt or FetchStmt or ListenStmt or LoadStmt or LockStmt or NotifyStmt or PrepareStmt
        or RefreshMatViewStmt or ReindexStmt or UnlistenStmt or VacuumStmt or VariableShowStmt;

    private static bool IsAboutServer(ParsedStatement statement) => statement.Statement is
        CreatedbStmt or DropdbStmt or AlterDatabaseStmt or AlterDatabaseSetStmt or AlterDatabaseRefreshCollStmt
        or CreateRoleStmt or DropRoleStmt or AlterRoleStmt or AlterRoleSetStmt or GrantRoleStmt or DropOwnedStmt or ReassignOwnedStmt
        or CreateTableSpaceStmt or DropTableSpaceStmt or AlterTableSpaceOptionsStmt or AlterTableMoveAllStmt or AlterSystemStmt
        || StatementShape.Of(statement) is [{ ObjectType: ObjectType.ObjectDatabase or ObjectType.ObjectRole or ObjectType.ObjectTablespace }, ..];

    private static bool CreateCanSay(ParsedStatement statement, StatementShape shape) => statement.Statement switch
    {
        // CREATE INDEX or CREATE VIEW has options, but no word for a column or a partition.
        AlterTableStmt when shape.ObjectType is not (ObjectType.ObjectTable or ObjectType.ObjectForeignTable or ObjectType.ObjectType) =>
            shape.Command is AlterTableType.AtSetRelOptions or AlterTableType.AtResetRelOptions or AlterTableType.AtSetTableSpace
                or AlterTableType.AtSetAccessMethod or AlterTableType.AtSetLogged or AlterTableType.AtSetUnLogged,
        AlterTableStmt => shape.Command is AlterTableType.AtAddColumn or AlterTableType.AtDropColumn or AlterTableType.AtColumnDefault
            or AlterTableType.AtSetNotNull or AlterTableType.AtDropNotNull or AlterTableType.AtSetExpression or AlterTableType.AtDropExpression
            or AlterTableType.AtSetStorage or AlterTableType.AtSetCompression or AlterTableType.AtAddConstraint or AlterTableType.AtAlterConstraint
            or AlterTableType.AtDropConstraint or AlterTableType.AtAlterColumnType or AlterTableType.AtAlterColumnGenericOptions
            or AlterTableType.AtSetLogged or AlterTableType.AtSetUnLogged or AlterTableType.AtSetAccessMethod or AlterTableType.AtSetTableSpace
            or AlterTableType.AtSetRelOptions or AlterTableType.AtResetRelOptions or AlterTableType.AtAddInherit or AlterTableType.AtDropInherit
            or AlterTableType.AtAddOf or AlterTableType.AtDropOf or AlterTableType.AtGenericOptions or AlterTableType.AtAttachPartition
            or AlterTableType.AtDetachPartition or AlterTableType.AtDetachPartitionFinalize or AlterTableType.AtAddIdentity
            or AlterTableType.AtSetIdentity or AlterTableType.AtDropIdentity,
        AlterCollationStmt or AlterDomainStmt or AlterEnumStmt or AlterExtensionStmt or AlterExtensionContentsStmt or AlterFdwStmt
            or AlterForeignServerStmt or AlterFunctionStmt or AlterOperatorStmt or AlterPolicyStmt or AlterPublicationStmt or AlterSeqStmt
            or AlterSubscriptionStmt or AlterTSDictionaryStmt or AlterTypeStmt or AlterUserMappingStmt => true,
        _ => false,
    };
}
