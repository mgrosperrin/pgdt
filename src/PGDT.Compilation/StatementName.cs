using System.Collections.Frozen;
using PGDT.Core.Kinds;
using PGDT.Parsing;
using PgSqlParser;
using SqlTokenKind = PGDT.Parsing.SqlTokenKind;

namespace PGDT.Compilation;

/// <summary>How to call a statement in a message: by its key words, such as <c>CREATE TABLE</c>.</summary>
internal static class StatementName
{
    // Longest first, because "FOREIGN" alone says nothing.
    private static readonly string[][] ObjectWords =
    [
        .. new[]
        {
            "TEXT SEARCH CONFIGURATION", "TEXT SEARCH DICTIONARY", "TEXT SEARCH PARSER", "TEXT SEARCH TEMPLATE", "FOREIGN DATA WRAPPER",
            "ACCESS METHOD", "DEFAULT PRIVILEGES", "EVENT TRIGGER", "FOREIGN TABLE", "MATERIALIZED VIEW", "OPERATOR CLASS", "OPERATOR FAMILY",
            "USER MAPPING", "AGGREGATE", "CAST", "COLLATION", "COLUMN", "CONVERSION", "DATABASE", "DOMAIN", "EXTENSION", "FUNCTION", "GROUP", "INDEX",
            "LANGUAGE", "OPERATOR", "POLICY", "PROCEDURE", "PUBLICATION", "ROLE", "ROUTINE", "RULE", "SCHEMA", "SEQUENCE", "SERVER", "STATISTICS",
            "SUBSCRIPTION", "SYSTEM", "TABLE", "TABLESPACE", "TRANSFORM", "TRIGGER", "TYPE", "USER", "VIEW", "CONSTRAINT",
        }.Select(words => words.Split(' ')),
    ];

    // CONSTRAINT is an object in COMMENT ON CONSTRAINT and says how a trigger works in CREATE CONSTRAINT TRIGGER.
    private static readonly FrozenSet<string> Modifiers = new[]
    {
        "CONSTRAINT", "DEFAULT", "GLOBAL", "LOCAL", "OR", "PROCEDURAL", "RECURSIVE", "REPLACE", "TEMP", "TEMPORARY", "TRUSTED", "UNIQUE", "UNLOGGED",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The name of a statement.</summary>
    public static string Of(ParsedStatement statement)
    {
        // These can start with WITH, VALUES or a parenthesis.
        switch (statement.Statement)
        {
            case SelectStmt:
                return "SELECT";
            case InsertStmt:
                return "INSERT";
            case UpdateStmt:
                return "UPDATE";
            case DeleteStmt:
                return "DELETE";
            case MergeStmt:
                return "MERGE";
        }

        var tokens = statement.Script.Tokens;
        var words = Enumerable.Range(0, tokens.Count).Skip(tokens.IndexAt(statement.Span.Start))
            .Where(index => tokens[index].Kind != SqlTokenKind.Comment)
            .Take(12).Select(index => tokens.TextOf(index).ToString().ToUpperInvariant()).ToArray();
        var isComment = words is ["COMMENT", "ON", ..];
        var verb = words switch
        {
            ["COMMENT", "ON", ..] => "COMMENT ON",
            ["SECURITY", "LABEL", ..] => "SECURITY LABEL",
            ["IMPORT", "FOREIGN", "SCHEMA", ..] => "IMPORT FOREIGN SCHEMA",
            _ => words[0],
        };
        if (!isComment && verb is not ("CREATE" or "ALTER" or "DROP"))
        {
            return verb;
        }

        for (var index = isComment ? 2 : 1; index < words.Length; index++)
        {
            var isLast = index + 1 == words.Length || !Modifiers.Contains(words[index]);
            var found = Array.Find(ObjectWords, candidate => words.AsSpan(index).StartsWith(candidate));
            if (found is not null && (isLast || isComment || found.Length > 1))
            {
                return $"{verb} {string.Join(' ', found)}";
            }

            if (isLast)
            {
                break;
            }
        }

        return verb;
    }

    /// <summary>A command of <c>ALTER TABLE</c> that <c>CREATE TABLE</c> cannot say, or <see langword="null"/>.</summary>
    public static string? Of(StatementShape shape) => shape.Command switch
    {
        AlterTableType.AtChangeOwner => "ALTER TABLE ... OWNER TO",
        AlterTableType.AtClusterOn or AlterTableType.AtDropCluster => "ALTER TABLE ... CLUSTER",
        AlterTableType.AtReplicaIdentity => "ALTER TABLE ... REPLICA IDENTITY",
        AlterTableType.AtSetStatistics => "ALTER TABLE ... SET STATISTICS",
        AlterTableType.AtSetOptions or AlterTableType.AtResetOptions => "ALTER TABLE ... ALTER COLUMN ... SET (...)",
        AlterTableType.AtValidateConstraint => "ALTER TABLE ... VALIDATE CONSTRAINT",
        AlterTableType.AtEnableRowSecurity or AlterTableType.AtDisableRowSecurity or AlterTableType.AtForceRowSecurity
            or AlterTableType.AtNoForceRowSecurity => "ALTER TABLE ... ROW LEVEL SECURITY",
        AlterTableType.AtEnableTrig or AlterTableType.AtEnableAlwaysTrig or AlterTableType.AtEnableReplicaTrig or AlterTableType.AtDisableTrig
            or AlterTableType.AtEnableTrigAll or AlterTableType.AtDisableTrigAll or AlterTableType.AtEnableTrigUser
            or AlterTableType.AtDisableTrigUser => "ALTER TABLE ... TRIGGER",
        AlterTableType.AtEnableRule or AlterTableType.AtEnableAlwaysRule or AlterTableType.AtEnableReplicaRule
            or AlterTableType.AtDisableRule => "ALTER TABLE ... RULE",
        _ => null,
    };
}
