namespace PGDT.TestKit.Tests;

[UnitTest]
public class TestCategoriesTests
{
    [Fact]
    public void A_test_without_a_category_or_with_two_is_reported() =>
        TestCategories.FindMiscategorizedTests([typeof(Sample), typeof(CategorizedSample), typeof(StaticSample)])
            .Should().BeEquivalentTo("Sample.None", "Sample.Two", "Sample.Hidden", "StaticSample.None");

    // Private, so that the runner and the assembly-wide rule ignore them.
#pragma warning disable xUnit1000, CA1822, IDE0051
    private sealed class Sample
    {
        [Fact]
        public void None() { }

        [Fact, UnitTest]
        public void One() { }

        [Fact, UnitTest, CorpusTest]
        public void Two() { }

        [Fact]
        private void Hidden() { }

        public void NotATest() { }
    }

    private static class StaticSample
    {
        [Fact]
        public static void None() { }
    }

    [IntegrationTest]
    private sealed class CategorizedSample
    {
        [Fact]
        public void Inherits_the_category_of_the_class() { }
    }
#pragma warning restore xUnit1000, CA1822, IDE0051
}
