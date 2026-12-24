using PGDT.Core.Options;
using PGDT.TestKit.ToyKinds;

namespace PGDT.Core.Tests;

[UnitTest]
public class OptionTests
{
    [Fact]
    public void Options_are_found_by_scanning()
    {
        var registry = new OptionRegistry([typeof(Toy).Assembly]);

        registry.Options.Values.Select(option => $"{option.Name} {option.FlagName} {option.Scope}").Should().Equal(
            "dropColumnsNotInSource --drop-columns-not-in-source Deployment", "includeSchemas --include-schemas Comparison",
            "largeTables --large-tables Deployment", "lockTimeout --lock-timeout Deployment");
        ProductAssemblies.Render(registry.Options["LockTimeout"].Description).Should().Be("The number of seconds to wait for a lock.");
    }

    [Fact]
    public void An_option_has_its_default_value_until_it_is_set()
    {
        OptionSet.Default.Get(Toy.LockTimeout).Should().Be(30);
        OptionSet.Default.With(Toy.LockTimeout, 5).Get(Toy.LockTimeout).Should().Be(5);
        OptionSet.Default.Get(Toy.LockTimeout).Should().Be(30);
    }

    [Fact]
    public void Values_are_read_from_text()
    {
        OptionSet.Default.WithText(Toy.LockTimeout, "12")!.Get(Toy.LockTimeout).Should().Be(12);
        OptionSet.Default.WithText(Toy.DropColumns, "True")!.Get(Toy.DropColumns).Should().BeTrue();
        OptionSet.Default.WithText(Toy.Mode, "copy")!.Get(Toy.Mode).Should().Be(ToyMode.Copy);
        OptionSet.Default.WithText(Toy.Schemas, "app, b,")!.Get(Toy.Schemas).Should().Equal("app", "b");

        OptionSet.Default.WithText(Toy.LockTimeout, "-1").Should().BeNull();
        OptionSet.Default.WithText(Toy.DropColumns, "yes").Should().BeNull();
        OptionSet.Default.WithText(Toy.Mode, "1").Should().BeNull();
    }

    [Fact]
    public void The_search_path_is_the_default_schema_unless_it_is_set()
    {
        new ProjectOptions().SearchPath.Should().Equal("public");
        new ProjectOptions { DefaultSchema = "app" }.SearchPath.Should().Equal("app");
        new ProjectOptions { DefaultSchema = "app", SearchPath = ["a", "b"] }.SearchPath.Should().Equal("a", "b");
    }

    [Theory]
    [InlineData(14)]
    [InlineData(20)]
    public void Only_supported_versions_are_accepted(int version)
    {
        var create = () => new ProjectOptions { PostgresVersion = version };

        create.Should().Throw<ArgumentOutOfRangeException>();
    }
}
