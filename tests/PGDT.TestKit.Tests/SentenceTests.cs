using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace PGDT.TestKit.Tests;

/// <summary>What people read is in a catalog of messages, and not in the code (rule C13).</summary>
[UnitTest]
public sealed partial class SentenceTests
{
    /// <summary>
    /// A Deployment script is for psql and for the history of a team: its comments are always in English. The registry of
    /// kinds and the generator of messages speak to those who write PGDT.
    /// </summary>
    private static readonly string[] English = ["src/PGDT.Deployment/DeploymentScript.cs", "src/PGDT.Core/Kinds/ElementKindRegistry.cs", "src/PGDT.Messages.Generator/MessageAccessorGenerator.cs"];

    [Fact]
    public void No_sentence_is_in_the_code()
    {
        var root = RootOf();
        var sentences =
            from path in Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            let name = Path.GetRelativePath(root, path).Replace('\\', '/')
            where !English.Contains(name) && !name.Contains("/obj/", StringComparison.Ordinal)
            from line in File.ReadLines(path)
            where Sentence().IsMatch(line) && !Developer().IsMatch(line)
            select $"{name}: {line.Trim()}";

        sentences.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Say(\"The table is empty.\");", true)]
    [InlineData("var text = $\"Cannot open {path}\";", true)]
    [InlineData("var text = \"Cannot connect.\";", true)]
    [InlineData("Say($\"{name} is missing\");", true)]
    [InlineData("throw new ArgumentException(\"The table is empty.\");", false)]
    [InlineData("// Say \"The table is empty.\"", false)]
    [InlineData("var sql = \"SELECT a FROM the_table\";", false)]
    public void A_sentence_is_recognised(string line, bool isOne) => (Sentence().IsMatch(line) && !Developer().IsMatch(line)).Should().Be(isOne);

    private static string RootOf([CallerFilePath] string path = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));

    /// <summary>A text that starts with a capital letter and goes on with a word in small letters, or a value and a verb.</summary>
    [GeneratedRegex("\"(PGDT|[A-Z][a-z]+) [a-z]{2,}|\\} (is|are|was|were|has|have|does|cannot|must|failed) ")]
    private static partial Regex Sentence();

    /// <summary>Exceptions are for those who call the code; users see a Diagnostic. The parser has its own words.</summary>
    [GeneratedRegex(@"Exception( \w+)?\(|""PGDT contributors""|message\.StartsWith\(|: base\(|Justification|Debug\.Assert|^\s*//|Obsolete\(")]
    private static partial Regex Developer();
}
