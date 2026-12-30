using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PGDT.TestKit.Tests;

[UnitTest]
public sealed partial class DocumentationTests
{
    private static readonly string Root = RepositoryRoot();

    private static readonly string[] SkippedFolders = ["bin", "obj", "node_modules", "artifacts", ".git", "server", "dist", ".vscode-test"];

    private static readonly string[] Programs = ["PGDT.Cli", "PGDT.LanguageServer"];

    [Fact]
    public void Every_link_of_the_documentation_leads_somewhere()
    {
        var broken = new List<string>();
        foreach (var page in Pages(Root))
        {
            foreach (var target in Link().Matches(WithoutCode(page)).Select(match => match.Groups["target"].Value))
            {
                if (target.Contains("://", StringComparison.Ordinal) || target.StartsWith("mailto:", StringComparison.Ordinal))
                {
                    continue;
                }

                var parts = target.Split('#', 2);
                var file = parts[0].Length == 0 ? page : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(page)!, Uri.UnescapeDataString(parts[0])));
                if ((!File.Exists(file) && !Directory.Exists(file)) || (parts.Length == 2 && Path.GetExtension(file) == ".md" && !Anchors(file).Contains(parts[1])))
                {
                    broken.Add($"{Path.GetRelativePath(Root, page)}: {target}");
                }
            }
        }

        broken.Should().BeEmpty();
    }

    [Fact]
    public void Every_page_for_users_is_in_the_index()
    {
        var folder = Path.Combine(Root, "docs", "user");
        var index = Path.Combine(folder, "index.md");
        var linked = Link().Matches(File.ReadAllText(index)).Select(match => Path.GetFullPath(Path.Combine(folder, match.Groups["target"].Value))).ToHashSet();

        // The index of the diagnostics has its own pages.
        Pages(folder).Where(page => page != index && !Path.GetFileName(page).StartsWith("PGDT", StringComparison.Ordinal)).Except(linked).Should().BeEmpty();
    }

    [Fact]
    public void Every_package_that_PGDT_distributes_has_a_notice()
    {
        var notices = File.ReadAllText(Path.Combine(Root, "THIRD-PARTY-NOTICES.md"));
        // What the restore of the two programs found, with what their packages need. A package without a file to run only serves the build.
        var used = Programs
            .Select(project => JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "artifacts", "obj", project, "project.assets.json")))!["targets"]!.AsObject())
            .SelectMany(targets => targets.SelectMany(target => target.Value!.AsObject()))
            .Where(library => (string)library.Value!["type"]! == "package" && (library.Value["runtime"] ?? library.Value["runtimeTargets"]) is JsonObject files && files.Any(file => !file.Key.EndsWith("/_._", StringComparison.Ordinal)))
            .Select(library => library.Key).Distinct().ToList();

        used.Should().Contain(package => package.StartsWith("Npgsql/", StringComparison.Ordinal));
        string.Join(", ", used.Where(package => !Notice(notices, package.Split('/')[0], package.Split('/')[1]))).Should()
            .BeEmpty("THIRD-PARTY-NOTICES.md needs the name, the version and the license of each of them");
    }

    [Fact]
    public void Every_file_has_the_same_version()
    {
        var version = Regex.Match(File.ReadAllText(Path.Combine(Root, "Directory.Build.props")), "<Version>(.+)</Version>").Groups[1].Value;

        // The other files are in eng/set-version.mjs, which a release runs: here, those that a user copies.
        Directory.EnumerateFiles(Path.Combine(Root, "samples"), "global.json", SearchOption.AllDirectories).Concat(Pages(Path.Combine(Root, "docs", "user")))
            .SelectMany(file => SdkVersion().Matches(File.ReadAllText(file)).Select(match => match.Groups["version"].Value)).Distinct().Should().Equal(version);
    }

    [Theory]
    [InlineData("Npgsql", "11.0.0", true)]
    [InlineData("Npgsql", "10.0.0", false)]
    [InlineData("Forgotten.Package", "1.0.0", false)]
    [InlineData("System.Text.Json", "11.0.0", true)]
    public void A_package_needs_its_name_and_its_version_in_the_notices(string package, string version, bool isThere) =>
        Notice("## Npgsql 11.0.0\n\nText\n\n## .NET 11\n\nWith `System.Text.Json`.\n\n## Other 2.0\n\nIt needs `Forgotten.Package`.\n", package, version).Should().Be(isThere);

    [Fact]
    public void The_workflows_of_the_samples_are_those_of_the_guide()
    {
        var guide = File.ReadAllText(Path.Combine(Root, "docs", "user", "guides", "ci-github-actions.md")).ReplaceLineEndings("\n");
        foreach (var workflow in Directory.GetFiles(Path.Combine(Root, "samples", "github-actions")))
        {
            guide.Should().Contain($"```yaml\n{File.ReadAllText(workflow).ReplaceLineEndings("\n")}```");
        }
    }

    /// <summary>Those of .NET itself have the notice of .NET, which names them without their versions.</summary>
    private static bool Notice(string notices, string package, string version) =>
        DotNetNotice().Match(notices.ReplaceLineEndings("\n")).Value.Contains($"`{package}`", StringComparison.Ordinal)
        || Regex.IsMatch(notices, $@"\b{Regex.Escape(package)}\b[^\n]*\b{Regex.Escape(version)}\b", RegexOptions.IgnoreCase);

    private static IEnumerable<string> Pages(string folder) =>
        Directory.EnumerateFiles(folder, "*.md").Concat(Directory.EnumerateDirectories(folder).Where(child => !SkippedFolders.Contains(Path.GetFileName(child))).SelectMany(Pages));

    /// <summary>The names that GitHub gives to the titles of a page.</summary>
    private static HashSet<string> Anchors(string page)
    {
        var anchors = new HashSet<string>();
        foreach (var title in Title().Matches(WithoutCode(page, keepsSpans: true)).Select(match => match.Groups["title"].Value))
        {
            var name = NotInAnchor().Replace(Link().Replace(title, match => match.Groups["text"].Value).ToLowerInvariant(), "").Replace(' ', '-');
            for (var (anchor, count) = (name, 1); !anchors.Add(anchor); count++)
            {
                anchor = $"{name}-{count}";
            }
        }

        return anchors;
    }

    private static string WithoutCode(string page, bool keepsSpans = false)
    {
        var text = Fence().Replace(File.ReadAllText(page).ReplaceLineEndings("\n"), "");
        return keepsSpans ? text : Span().Replace(text, "code");
    }

    private static string RepositoryRoot([CallerFilePath] string path = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));

    [GeneratedRegex(@"\[(?<text>[^\]]*)\]\((?<target>[^)\s]+)\)")]
    private static partial Regex Link();

    [GeneratedRegex("""PGDT\.Sdk(?:/|": ")(?<version>[0-9][^"]*)""")]
    private static partial Regex SdkVersion();

    [GeneratedRegex(@"^## \.NET .*?(?=^## |\z)", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex DotNetNotice();

    [GeneratedRegex(@"^#+ +(?<title>.+?) *$", RegexOptions.Multiline)]
    private static partial Regex Title();

    [GeneratedRegex(@"[^\p{L}\p{N} _-]")]
    private static partial Regex NotInAnchor();

    [GeneratedRegex(@"^ *(?<fence>```+|~~~+).*?^ *\k<fence> *$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex Fence();

    [GeneratedRegex(@"(?<ticks>`+)[^`\n]+?\k<ticks>")]
    private static partial Regex Span();
}
