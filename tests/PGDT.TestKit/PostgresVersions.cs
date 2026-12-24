using System.Globalization;
using System.Reflection;
using Xunit;
using Xunit.Sdk;
using Xunit.v3;

namespace PGDT.TestKit;

/// <summary>The PostgreSQL major versions that integration tests run on.</summary>
public static class PostgresVersions
{
    /// <summary>Comma-separated major versions, for example <c>15,16,17,18,19</c>.</summary>
    public const string EnvironmentVariable = "PGDT_PG_VERSIONS";

    /// <summary>The version used when <see cref="EnvironmentVariable"/> is not set.</summary>
    public const int Default = 17;

    /// <summary>Every version PGDT supports (ADR 0005).</summary>
    public static IReadOnlyList<int> Supported { get; } = [15, 16, 17, 18, 19];

    /// <summary>The versions selected for this run.</summary>
    public static IReadOnlyList<int> Selected { get; } =
        Parse(Environment.GetEnvironmentVariable(EnvironmentVariable));

    internal static IReadOnlyList<int> Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [Default];
        }

        var versions = new SortedSet<int>();
        foreach (var part in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var version)
                || !Supported.Contains(version))
            {
                throw new InvalidOperationException(
                    $"{EnvironmentVariable} contains '{part}'. Expected a comma-separated list of: {string.Join(", ", Supported)}.");
            }

            versions.Add(version);
        }

        return versions.Count == 0 ? [Default] : [.. versions];
    }
}

/// <summary>
/// Supplies the PostgreSQL major version to a theory: one test case per version in <see cref="PostgresVersions.Selected"/>.
/// </summary>
/// <remarks>Set <see cref="Minimum"/> or <see cref="Maximum"/> for behaviour that only some versions have.</remarks>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PostgresVersionDataAttribute : DataAttribute
{
    /// <summary>The oldest version the test applies to.</summary>
    public int Minimum { get; init; } = int.MinValue;

    /// <summary>The newest version the test applies to.</summary>
    public int Maximum { get; init; } = int.MaxValue;

    /// <inheritdoc />
    public override ValueTask<IReadOnlyCollection<ITheoryDataRow>> GetData(
        MethodInfo testMethod, DisposalTracker disposalTracker)
    {
        ITheoryDataRow[] rows =
        [
            .. PostgresVersions.Selected
                .Where(version => version >= Minimum && version <= Maximum)
                .Select(version => new TheoryDataRow<int>(version)),
        ];

        // A theory without data fails, but "none of the selected versions applies" is a legitimate outcome.
        return new(rows.Length > 0
            ? rows
            : [new TheoryDataRow<int>(0) { Skip = "None of the selected PostgreSQL versions applies to this test." }]);
    }

    /// <inheritdoc />
    public override bool SupportsDiscoveryEnumeration() => true;
}
