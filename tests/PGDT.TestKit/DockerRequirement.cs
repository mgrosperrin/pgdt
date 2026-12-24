using Xunit;

namespace PGDT.TestKit;

/// <summary>Decides what a missing Docker means: a skipped test on a developer machine, a failure in CI.</summary>
public static class DockerRequirement
{
    /// <summary>Set to <c>1</c> to fail, instead of skip, when Docker is missing.</summary>
    public const string EnvironmentVariable = "PGDT_REQUIRE_DOCKER";

    internal static void HandleMissingDocker(string? requireDocker, Exception cause)
    {
        if (requireDocker == "1")
        {
            throw new InvalidOperationException(
                $"Docker is not available and {EnvironmentVariable}=1 forbids skipping integration tests.", cause);
        }

        Assert.Skip(
            $"Docker is not available, so integration tests are skipped. Start Docker to run them, or set {EnvironmentVariable}=1 to make this a failure.");
    }
}
