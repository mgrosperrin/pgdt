// Compiled into every *.Tests project (see Directory.Build.targets), so that each checks the assemblies it uses.
using System.Runtime.CompilerServices;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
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
    public void Only_the_command_line_writes_to_the_console() =>
        ProductAssemblies.All
            .Where(assembly => assembly.GetName().Name != "PGDT.Cli"
                && assembly.GetReferencedAssemblies().Any(reference => reference.Name == "System.Console"))
            .Should().BeEmpty();

    [Fact]
    public void Every_message_is_translatable_text()
    {
        var catalog = ProductAssemblies.Messages;
        foreach (var id in catalog.Ids)
        {
            catalog.Render(new Message(id), PseudoLocale.Culture).Should().StartWith("[").And.EndWith("]");
        }
    }

    [Fact]
    public void Kinds_and_options_are_consistent_and_kinds_have_a_page()
    {
        _ = new OptionRegistry(ProductAssemblies.All);
        foreach (var kind in new ElementKindRegistry(ProductAssemblies.All).Kinds)
        {
            File.Exists(Path.Combine(RepositoryRoot(), "docs", "user", kind.DocumentationPage)).Should().BeTrue(
                $"{kind.Id} needs the page {kind.DocumentationPage}");
        }
    }

    private static string RepositoryRoot([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));
}
