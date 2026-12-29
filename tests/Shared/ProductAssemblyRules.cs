// Compiled into every *.Tests project (see Directory.Build.targets), so that each checks the assemblies it uses.
using System.Runtime.CompilerServices;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;

namespace PGDT.TestKit.EveryAssembly;

[UnitTest]
public class ProductAssemblyRules
{
    [Fact]
    public void Every_diagnostic_has_a_message_and_a_page() =>
        ProductAssemblies.FindIncompleteDiagnostics(
            ProductAssemblies.All, ProductAssemblies.Messages, Path.Combine(RepositoryRoot(), "docs", "user", "diagnostics"))
            .Should().BeEmpty();

    [Fact]
    public void Every_message_is_used() =>
        ProductAssemblies.All.SelectMany(ProductAssemblies.FindUnusedMessages).Should().BeEmpty();

    [Fact]
    public void Only_the_programs_use_the_console() =>
        ProductAssemblies.All
            .Where(assembly => assembly.GetName().Name is not ("PGDT.Cli" or "PGDT.LanguageServer")
                && assembly.GetReferencedAssemblies().Any(reference => reference.Name == "System.Console"))
            .Should().BeEmpty();

    [Fact]
    public void Every_message_can_be_translated_and_keeps_its_arguments()
    {
        var messages = ProductAssemblies.All.SelectMany(ProductAssemblies.FindMessageMethods).Select(ProductAssemblies.Example).ToArray();

        messages.Select(message => message.Id).Should().BeEquivalentTo(ProductAssemblies.Messages.Ids);
        foreach (var message in messages)
        {
            var text = ProductAssemblies.Render(message, PseudoLocale.Culture);
            text.Should().StartWith("[").And.EndWith("]").And.NotContainAny("{", "}");
            foreach (var argument in message.Arguments)
            {
                text.Should().Contain(argument.Value.ToString(), message.Id);
            }
        }
    }

    [Fact]
    public void Kinds_and_options_are_consistent_and_kinds_have_a_page()
    {
        _ = new OptionRegistry(ProductAssemblies.All);

        // The toy kinds read the same statements as the real ones.
        var toys = typeof(ProductAssemblies).Assembly;
        var kinds = new[] { ProductAssemblies.All.Remove(toys), [toys] }.SelectMany(assemblies => new ElementKindRegistry(assemblies).Kinds);
        foreach (var kind in kinds)
        {
            File.Exists(Path.Combine(RepositoryRoot(), "docs", "user", kind.DocumentationPage)).Should().BeTrue(
                $"{kind.Id} needs the page {kind.DocumentationPage}");
        }
    }

    [Fact]
    public void Names_in_the_texts_of_a_kind_follow_a_rename()
    {
        // The toy kinds are not used for this.
        var registry = new ElementKindRegistry(ProductAssemblies.All.Remove(typeof(ProductAssemblies).Assembly));
        registry.Kinds.Where(kind => registry.PartsOf(kind.Id).Any(part => part is not INameRewriter
                && part.Properties.Any(property => property.Comparison is PropertyComparison.Expression or PropertyComparison.TypeName)))
            .Select(kind => kind.Id).Should().BeEmpty("a type or an expression has names, which INameRewriter changes");
    }

    private static string RepositoryRoot([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));
}
