using Xunit.Sdk;

namespace PGDT.TestKit.Tests;

[UnitTest]
public class DockerRequirementTests
{
    private static readonly TimeoutException Cause = new("no daemon");

    [Fact]
    public void Missing_docker_fails_the_test_when_docker_is_required()
    {
        var handle = () => DockerRequirement.HandleMissingDocker("1", Cause);

        handle.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{DockerRequirement.EnvironmentVariable}*")
            .WithInnerException<TimeoutException>().WithMessage("no daemon");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    public void Missing_docker_skips_the_test_otherwise(string? requireDocker)
    {
        var handle = () => DockerRequirement.HandleMissingDocker(requireDocker, Cause);

        handle.Should().Throw<SkipException>().WithMessage("*Docker is not available*");
    }
}
