using Npgsql;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Parsing.Tests;

public class SyntaxCorpusTests(PostgresFixture postgres)
{
    private static readonly PostgresSqlParser Sql = PostgresSqlParser.Instance;

    [Fact, UnitTest]
    public void The_corpus_is_large_enough() =>
        SyntaxCorpus.Statements.Count(statement => statement.Since <= PostgresSqlParser.GrammarVersion)
            .Should().BeGreaterThanOrEqualTo(200);

    [Fact, UnitTest]
    public void Statements_of_the_grammar_version_and_older_parse() =>
        Failures(statement => statement.Since <= PostgresSqlParser.GrammarVersion, statement =>
        {
            var script = Sql.ParseScript(SourceText.From(statement.Sql));
            return script.Errors.Count > 0 ? script.Errors[0].Detail
                : script.Statements.Count != 1 ? $"{script.Statements.Count} statements"
                : null;
        }).Should().BeEmpty();

    [Fact, UnitTest]
    public void Newer_syntax_is_an_error_and_not_a_crash() =>
        Failures(statement => statement.Since > PostgresSqlParser.GrammarVersion, statement =>
            Sql.ParseScript(SourceText.From(statement.Sql)).Errors is [{ Kind: SqlSyntaxErrorKind.Syntax }]
                ? null
                : "no syntax error").Should().BeEmpty();

    [Fact, UnitTest]
    public void Deparsed_statements_parse_to_the_same_tree() =>
        Failures(statement => statement.Since <= PostgresSqlParser.GrammarVersion && !CannotBeDeparsed(statement), statement =>
        {
            var original = Sql.ParseScript(SourceText.From(statement.Sql)).Statements[0].Node;
            var deparsed = Sql.Deparse(original);
            var again = Sql.ParseScript(SourceText.From(deparsed));
            return again.Errors.Count == 0 && again.Statements[0].Node.EqualsIgnoringLocations(original) ? null : deparsed;
        }).Should().BeEmpty();

    /// <summary>libpg_query 18.1 loses the name of the parameter, so PGDT refuses.</summary>
    private static bool CannotBeDeparsed(CorpusStatement statement) =>
        statement.Sql.Contains("ON PARAMETER", StringComparison.Ordinal);

    [Fact, UnitTest]
    public void What_the_library_deparses_wrongly_is_refused()
    {
        var grant = SyntaxCorpus.Statements.First(CannotBeDeparsed);
        var node = Sql.ParseScript(SourceText.From(grant.Sql)).Statements[0].Node;

        var deparse = () => Sql.Deparse(node);

        deparse.Should().Throw<ArgumentException>();
    }

    [Fact, UnitTest]
    public void The_splitter_agrees_with_the_parser()
    {
        var script = SourceText.From(string.Concat(SyntaxCorpus.Statements
            .Where(statement => statement.Since <= PostgresSqlParser.GrammarVersion)
            .Select(statement => $"/* {statement.File}; */ {statement.Sql} -- é;\n;\n")));

        var parsed = Sql.ParseScript(script);

        parsed.Errors.Should().BeEmpty();
        parsed.Statements.Select(statement => statement.Span).Should().Equal(Sql.Split(script));
    }

    /// <summary>
    /// Asks a real server to parse each statement, without running it: any answer but a syntax error means that its
    /// grammar accepts the statement. Keeps the version folders honest.
    /// </summary>
    [Theory, PostgresVersionData, IntegrationTest]
    public async Task The_server_accepts_what_the_folders_say(int version)
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: cancellation);
        await using var connection = await database.OpenConnectionAsync(cancellation);
        var wrong = new List<string>();

        foreach (var statement in SyntaxCorpus.Statements)
        {
            var accepted = true;
            try
            {
                await using var command = new NpgsqlCommand(statement.Sql, connection);
                await command.PrepareAsync(cancellation);
            }
            catch (PostgresException exception)
            {
                accepted = exception.SqlState != PostgresErrorCodes.SyntaxError;
            }

            if (accepted != (version >= statement.Since))
            {
                wrong.Add($"{statement.Since}/{statement.File}: {(accepted ? "accepted" : "refused")}: {statement.Sql}");
            }
        }

        string.Join('\n', wrong).Should().BeEmpty();
    }

    private static string Failures(Func<CorpusStatement, bool> filter, Func<CorpusStatement, string?> check) =>
        string.Join('\n',
           from statement in SyntaxCorpus.Statements.Where(filter)
           let failure = check(statement)
           where failure is not null
           select $"{statement.Since}/{statement.File}: {failure} <- {statement.Sql}");
}
