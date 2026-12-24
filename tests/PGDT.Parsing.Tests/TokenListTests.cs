using PGDT.Text;

namespace PGDT.Parsing.Tests;

[UnitTest]
public class TokenListTests
{
    [Theory]
    [InlineData("SELECT é, 😀x FROM \"T\"", "Keyword:SELECT Identifier:é Punctuation:, Identifier:😀x Keyword:FROM Identifier:\"T\"")]
    [InlineData("a::int := 'é' -- fin", "Identifier:a Operator::: Keyword:int Operator::= StringLiteral:'é' Comment:-- fin")]
    [InlineData("1.5 $1 /* c */ $$b$$", "NumericLiteral:1.5 Parameter:$1 Comment:/* c */ StringLiteral:$$b$$")]
    [InlineData("\\d t", "Punctuation:\\ Identifier:d Identifier:t")]
    [InlineData("", "")]
    public void Valid_tokens(string sql, string expected) => Describe(sql).Should().Be(expected);

    [Theory]
    [InlineData("é 'abc; SELECT 1", "Identifier:é Error:'abc; SELECT 1")]
    [InlineData("a \"b c", "Identifier:a Error:\"b c")]
    [InlineData("a /* b", "Identifier:a Error:/* b")]
    [InlineData("a $x$ b $y$", "Identifier:a Error:$x$ b $y$")]
    [InlineData("😀 1ab, c 2de; d", "Identifier:😀 Error:1ab Punctuation:, Identifier:c Error:2de Punctuation:; Identifier:d")]
    [InlineData("a \"\" b", "Identifier:a Error:\"\" Identifier:b")]
    [InlineData("E'\\u12';x", "Error:E'\\u12' Punctuation:; Identifier:x")]
    [InlineData("E'a \\u12 \\' b; '' c'; 'd'", "Error:E'a \\u12 \\' b; '' c' Punctuation:; StringLiteral:'d'")]
    [InlineData("E'\\u12' \n ", "Error:E'\\u12'")]
    [InlineData("E'\\u12' \n 'b'", "Error:E'\\u12' \n 'b'")]
    [InlineData("a \0 'b'", "Identifier:a Error:\0 StringLiteral:'b'")]
    public void An_invalid_token_does_not_hide_the_others(string sql, string expected)
    {
        Describe(sql).Should().Be(expected);

        var tokens = PostgresSqlParser.Instance.Scan(SourceText.From(sql));
        tokens.Errors.Select(error => error.Span).Should().Equal(
            tokens.Where(token => token.Kind == SqlTokenKind.Error).Select(token => token.Span));
    }

    [Fact]
    public void The_cost_of_an_invalid_token_does_not_depend_on_the_length_of_the_text()
    {
        // With a cost in the square of the length, this takes minutes.
        foreach (var invalid in (string[])["1x ", "a\0", "\0 ", "E'\\u1' "])
        {
            var tokens = PostgresSqlParser.Instance.Scan(SourceText.From(string.Concat(Enumerable.Repeat(invalid, 50_000))));

            tokens.Errors.Should().HaveCount(50_000);
        }
    }

    [Fact]
    public void Tokens_are_the_same_wherever_an_invalid_text_is_read_in_parts()
    {
        // Each kind of token falls on a limit between two parts for some of the lengths.
        const string Tokens = "'x'\n'y' -- c\n 'z' \"é 😀\" 'a''b' /* c */ x>=y::int $q$ d $q$ E'\\'' 1.5e3 😀x := -- fin\n";
        var expected = Kinds(Tokens);
        for (var padding = 4096 - Tokens.Length; padding <= 4096; padding++)
        {
            Kinds("1x" + new string(' ', padding) + Tokens).Should().Equal([SqlTokenKind.Error, .. expected]);
        }

        Kinds("1x '" + new string('a', 20_000) + "' b").Should()
            .Equal(SqlTokenKind.Error, SqlTokenKind.StringLiteral, SqlTokenKind.Identifier);

        static IEnumerable<SqlTokenKind> Kinds(string sql) =>
            PostgresSqlParser.Instance.Scan(SourceText.From(sql)).Select(token => token.Kind);
    }

    [Fact]
    public void Keyword_categories_tell_which_words_can_be_names()
    {
        var tokens = PostgresSqlParser.Instance.Scan(SourceText.From("table name between left x"));

        tokens.Select(token => token.KeywordCategory).Should().Equal(
            SqlKeywordCategory.Reserved, SqlKeywordCategory.Unreserved, SqlKeywordCategory.ColumnName,
            SqlKeywordCategory.TypeOrFunctionName, SqlKeywordCategory.None);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(4, 1)]
    [InlineData(6, 2)]
    public void Index_at_an_offset_is_the_token_there_or_the_next(int offset, int expected) =>
        PostgresSqlParser.Instance.Scan(SourceText.From("ab  c ")).IndexAt(offset).Should().Be(expected);

    private static string Describe(string sql)
    {
        var tokens = PostgresSqlParser.Instance.Scan(SourceText.From(sql));
        return string.Join(' ', tokens.Select(token => $"{token.Kind}:{tokens.Source.GetText(token.Span)}"));
    }
}
