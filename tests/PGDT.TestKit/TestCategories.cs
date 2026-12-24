using System.Reflection;
using Xunit.v3;

namespace PGDT.TestKit;

/// <summary>The values of the <c>Category</c> trait that CI filters on.</summary>
public static class TestCategories
{
    /// <summary>The trait name, as used by <c>dotnet test --filter Category=Unit</c>.</summary>
    public const string TraitName = "Category";

    /// <summary>Fast, in-process, no Docker.</summary>
    public const string Unit = "Unit";

    /// <summary>Needs a PostgreSQL container.</summary>
    public const string Integration = "Integration";

    /// <summary>Runs over a large body of real-world SQL.</summary>
    public const string Corpus = "Corpus";

    /// <summary>Builds projects with the packages of this repository, in other processes. No Docker, but slow.</summary>
    public const string Build = "Build";

    /// <summary>
    /// Lists the tests of an assembly that do not have exactly one category, as <c>Type.Method</c>.
    /// </summary>
    public static IReadOnlyList<string> FindMiscategorizedTests(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return FindMiscategorizedTests(assembly.GetTypes().Where(type => type.IsVisible && !(type.IsAbstract && !type.IsSealed)));
    }

    internal static IReadOnlyList<string> FindMiscategorizedTests(IEnumerable<Type> types) =>
    [
        .. from type in types
           from method in type.GetMethods(AnyMethod)
           where method.GetCustomAttributes().OfType<IFactAttribute>().Any()
           where CategoriesOf(type, method).Distinct(StringComparer.Ordinal).Count() != 1
           select $"{type.Name}.{method.Name}",
    ];

    // xUnit also runs private test methods, and the static ones of a static class.
    private const BindingFlags AnyMethod =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static IEnumerable<string> CategoriesOf(Type type, MethodInfo method) =>
        method.GetCustomAttributes()
            .Concat(type.GetCustomAttributes())
            .OfType<ITraitAttribute>()
            .SelectMany(attribute => attribute.GetTraits())
            .Where(trait => trait.Key == TraitName)
            .Select(trait => trait.Value);
}

/// <summary>Marks a test that builds projects as a user does (<c>Category=Build</c>).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class BuildTestAttribute : Attribute, ITraitAttribute
{
    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        [new(TestCategories.TraitName, TestCategories.Build)];
}

/// <summary>Marks a fast in-process test (<c>Category=Unit</c>).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class UnitTestAttribute : Attribute, ITraitAttribute
{
    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        [new(TestCategories.TraitName, TestCategories.Unit)];
}

/// <summary>Marks a test that needs a PostgreSQL container (<c>Category=Integration</c>).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class IntegrationTestAttribute : Attribute, ITraitAttribute
{
    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        [new(TestCategories.TraitName, TestCategories.Integration)];
}

/// <summary>Marks a test over real-world SQL (<c>Category=Corpus</c>).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class CorpusTestAttribute : Attribute, ITraitAttribute
{
    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        [new(TestCategories.TraitName, TestCategories.Corpus)];
}
