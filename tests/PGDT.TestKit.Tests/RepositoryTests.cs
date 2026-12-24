using System.Runtime.CompilerServices;

namespace PGDT.TestKit.Tests;

[UnitTest]
public class RepositoryTests
{
    private static readonly string[] ProjectFolders = ["src", "tests", "tools"];

    [Fact]
    public void Every_project_is_in_the_solution()
    {
        var root = Path.GetFullPath(Path.Combine(ThisFolder(), "..", ".."));
        var solution = File.ReadAllText(Path.Combine(root, "PGDT.slnx"));

        var projects = ProjectFolders
            .Select(folder => Path.Combine(root, folder))
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.csproj", SearchOption.AllDirectories))
            .Select(project => Path.GetRelativePath(root, project).Replace('\\', '/'))
            .ToList();

        projects.Should().NotBeEmpty();
        projects.Where(project => !solution.Contains($"\"{project}\"", StringComparison.Ordinal)).Should().BeEmpty(
            "a project outside PGDT.slnx is neither built nor tested by CI");
    }

    private static string ThisFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
