using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;

namespace PGDT.Core.Tests;

[UnitTest]
public class NameTests
{
    [Theory]
    [InlineData("Orders", "orders")]
    [InlineData("App . x", null)]
    [InlineData("App.Orders", "app.orders")]
    [InlineData("\"App\".Orders", "\"App\".orders")]
    [InlineData("\"a.b\".\"c\"\"d\"", "\"a.b\".\"c\"\"d\"")]
    [InlineData("\"orders\"", "orders")]
    [InlineData("ÉTAT.été", "État.été")]
    [InlineData("_a$1.b", "_a$1.b")]
    [InlineData("\"1a\"", "\"1a\"")]
    [InlineData("1a", null)]
    [InlineData("\"\"", null)]
    [InlineData("a.", null)]
    [InlineData(".a", null)]
    [InlineData("\"a", null)]
    [InlineData("a b", null)]
    [InlineData("", null)]
    public void Names_are_read_and_written_with_the_rules_of_postgresql(string text, string? expected)
    {
        QualifiedName.TryParse(text, out var name).Should().Be(expected is not null);

        name?.ToString().Should().Be(expected);
        if (name is not null)
        {
            QualifiedName.Parse(name.ToString()).Should().Be(name);
            QualifiedName.Parse(name.ToSql()).Should().Be(name);
        }
    }

    [Fact]
    public void Folding_does_not_depend_on_the_ambient_culture() =>
        AmbientCulture.ForEach(() => QualifiedName.Parse("TITLE_I").ToString()).Should().AllBe("title_i");

    [Fact]
    public void A_name_that_postgresql_would_cut_is_reported()
    {
        NameDiagnostics.CheckLength(new string('a', 63), null).Should().BeNull();
        NameDiagnostics.CheckLength(new string('é', 31), null).Should().BeNull();

        ProductAssemblies.Render([NameDiagnostics.CheckLength(new string('é', 32), null)!]).Should().Contain("Length of this name: 64");
        NameDiagnostics.CheckLength(new string('a', 64), null)!.Code.Should().Be("PGDT2001");
    }

    [Theory]
    [InlineData("table:app.orders")]
    [InlineData("foreign-key:app.orders.\"a:b(c\"")]
    [InlineData("function:app.add(integer, numeric(10,2))")]
    [InlineData("function:app.now()")]
    public void Ids_have_a_text_form(string text)
    {
        var id = ElementId.Parse(text);

        id.ToString().Should().Be(text);
        ElementId.Parse(id.ToString()).Should().Be(id);
    }

    [Theory]
    [InlineData("app.orders")]
    [InlineData("Table:a")]
    [InlineData("table:")]
    [InlineData(":a")]
    [InlineData("function:a(b")]
    [InlineData("table:a b")]
    public void Text_that_is_not_an_id(string text) => ElementId.TryParse(text, out _).Should().BeFalse();

    [Fact]
    public void Overloads_have_different_ids()
    {
        ElementId[] ids = [ElementId.Parse("f:a(text)"), ElementId.Parse("f:a()"), ElementId.Parse("f:a"), ElementId.Parse("f:a(integer)")];

        ids.Distinct().Should().HaveCount(4);
        ids.Order().Select(id => id.ToString()).Should().Equal("f:a", "f:a()", "f:a(integer)", "f:a(text)");
    }
}
