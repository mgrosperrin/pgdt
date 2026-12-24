using System.Globalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.TestKit.ToyKinds;
using PGDT.Text;

namespace PGDT.Core.Tests;

[UnitTest]
public class MessageTests
{
    private static readonly MessageCatalog Catalog = ProductAssemblies.Messages;

    [Fact]
    public void Arguments_are_shown_the_same_way_in_every_culture()
    {
        var message = CoreMessages.PGDT2001("Été", 63, 1234567);

        AmbientCulture.ForEach(() => Catalog.Render(message, CultureInfo.GetCultureInfo("fr-FR"))).Should().AllBe(
            "The name Été is too long: PostgreSQL would cut it. Maximum length in UTF-8 bytes: 63. Length of this name: 1234567.");
    }

    [Fact]
    public void The_pseudo_locale_changes_the_text_and_keeps_the_arguments()
    {
        var operation = ToyProject.Plan(ToyProject.Compile("CREATE TABLE app.orders (id int)"), Model.Empty)[0];

        ProductAssemblies.Render(operation.Description).Should().Be("Create the table app.orders.");
        ProductAssemblies.Render(operation.Description, PseudoLocale.Culture).Should().Be("[Çrééààtéé théé [tààbléé] app.orders.]");
    }

    [Fact]
    public void Every_diagnostic_renders_under_the_pseudo_locale_with_its_arguments()
    {
        var location = SourceLocation.Create("a.sql", SourceText.From("abc"), new(1, 1));
        Diagnostic[] diagnostics =
        [
            NameDiagnostics.CheckLength(new string('a', 64), location)!,
            .. ToyProject.Analyze(new(), "CREATE TABLE a (); CREATE TABLE b (x int REFERENCES zz); COMMENT ON TABLE a IS 'x'; COMMENT ON TABLE a IS 'y'; CREATE VIEW a AS SELECT 1; DROP TABLE a").Diagnostics,
        ];

        diagnostics.Select(diagnostic => diagnostic.Descriptor).Should().BeEquivalentTo(
            new DiagnosticRegistry(ProductAssemblies.All).Descriptors, "a new Diagnostic needs a case here or in the tests of its project");
        foreach (var diagnostic in diagnostics)
        {
            var text = Catalog.Render(diagnostic.Message, PseudoLocale.Culture);
            text.Should().StartWith("[").And.EndWith("]").And.NotContainAny("{", "}");
            foreach (var argument in diagnostic.Message.Arguments)
            {
                text.Should().Contain(argument.Value.ToString());
            }
        }
    }

    [Fact]
    public void A_translation_is_found_without_code_and_the_rest_stays_in_english()
    {
        // PGDT.Core.Tests/TestMessages.fr.resx translates one of the two messages.
        var catalog = new MessageCatalog([typeof(MessageTests).Assembly]);
        var french = CultureInfo.GetCultureInfo("fr-FR");

        catalog.Render(TestMessages.TestTranslated("x"), french).Should().Be("Traduit : x");
        catalog.Render(TestMessages.TestNotTranslated("x"), french).Should().Be("x is not translated.");
        catalog.Render(TestMessages.TestTranslated("x"), CultureInfo.GetCultureInfo("de")).Should().Be("Translated {braces}: x");
    }

    [Fact]
    public void Two_catalogs_cannot_have_the_same_message()
    {
        var create = () => new MessageCatalog([typeof(MessageTests).Assembly, typeof(MessageTests).Assembly]);

        create.Should().Throw<InvalidOperationException>().WithMessage("*test.*");
    }

    [Theory]
    [InlineData("a {b} {{c}} {b}", "a |{b}| {c} |{b}")]
    [InlineData("", "")]
    [InlineData("a { b", null)]
    [InlineData("a } b", null)]
    [InlineData("a {0}", null)]
    [InlineData("a {}", null)]
    public void Templates_have_named_placeholders(string text, string? expected)
    {
        var parse = () => string.Join('|', MessageTemplate.Parse(text).Parts.Select(part => part.IsPlaceholder ? $"{{{part.Text}}}" : part.Text));

        if (expected is null)
        {
            parse.Should().Throw<FormatException>();
        }
        else
        {
            parse().Should().Be(expected);
        }
    }

    [Fact]
    public void The_rules_find_what_is_missing()
    {
        ProductAssemblies.FindUnusedMessages(typeof(MessageTests).Assembly).Should().Equal("TestMessages.TestUnused");
        ProductAssemblies.FindIncompleteDiagnostics([typeof(NameDiagnostics).Assembly], new MessageCatalog([]), "nowhere")
            .Should().Equal("PGDT2001 has no message", "PGDT2001 has no page");
    }
}
