using System.Collections.Immutable;
using Google.Protobuf;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Elements.Routines;

/// <summary>The body of a routine: a text, or SQL that PostgreSQL reads when it creates the routine.</summary>
internal static class RoutineBody
{
    /// <summary>The statements of <c>BEGIN ATOMIC</c>, or the only <c>RETURN</c>.</summary>
    public static ImmutableArray<IMessage> StatementsOf(Node body) => body.ReturnStmt is { } result ? [result]
        : body.List is { } block ? [.. block.Items.SelectMany(items => items.List?.Items.AsEnumerable() ?? []).Where(node => node.NodeCase != Node.NodeOneofCase.None).Select(node => node.Unwrap()!)]
        : [];

    /// <summary>The statements in the value of <see cref="RoutineDefinition.SqlBody"/>.</summary>
    public static ImmutableArray<IMessage> Parse(string sql) =>
        PostgresSqlParser.Instance.ParseScript(SourceText.From($"CREATE FUNCTION f() RETURNS int LANGUAGE sql\n{sql}")) is { Errors.Count: 0, Statements: [{ Statement: CreateFunctionStmt { SqlBody: { } body } }] }
            ? StatementsOf(body) : [];

    /// <summary>The statements as one body.</summary>
    public static string ToSql(ImmutableArray<IMessage> statements) => statements is [ReturnStmt result]
        ? $"RETURN {ExpressionToSql(result.Returnval)}"
        : $"BEGIN ATOMIC\n{string.Concat(statements.Select(statement => $"    {(statement is ReturnStmt value ? $"RETURN {ExpressionToSql(value.Returnval)}" : PostgresSqlParser.Instance.Deparse(statement))};\n"))}END";

    /// <summary>The text with the line endings of PostgreSQL, whatever Git did to the file.</summary>
    public static string WithLineFeeds(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string ExpressionToSql(Node expression) => PostgresSqlParser.Instance.Deparse(expression.Unwrap()!);
}
