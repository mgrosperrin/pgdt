// Compiled into every *.Tests project (see Directory.Build.targets).

[assembly: AssemblyFixture(typeof(PostgresFixture))]

namespace PGDT.TestKit.EveryAssembly;

public class TestAssemblyRules
{
    [Fact, UnitTest]
    public void Every_test_has_exactly_one_category() =>
        TestCategories.FindMiscategorizedTests(typeof(TestAssemblyRules).Assembly).Should().BeEmpty(
            "CI selects tests by category, so a test without one would never run");
}
