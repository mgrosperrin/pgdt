namespace PGDT.TestKit.Tests;

[UnitTest]
public class PostgresVersionsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" , ")]
    public void Parse_without_a_version_selects_the_default(string? value) =>
        PostgresVersions.Parse(value).Should().Equal(PostgresVersions.Default);

    [Fact]
    public void Parse_sorts_versions_and_removes_duplicates() =>
        PostgresVersions.Parse(" 19, 15,17 ,15").Should().Equal(15, 17, 19);

    [Theory]
    [InlineData("14")]
    [InlineData("17.2")]
    [InlineData("17;18")]
    [InlineData("latest")]
    public void Parse_rejects_what_is_not_a_supported_version(string value)
    {
        var parse = () => PostgresVersions.Parse(value);

        parse.Should().Throw<InvalidOperationException>().WithMessage($"*'{value}'*15, 16, 17, 18, 19*");
    }
}
