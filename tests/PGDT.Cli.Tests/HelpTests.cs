using System.Globalization;
using System.Text;
using PGDT.Core.Messages;

namespace PGDT.Cli.Tests;

/// <summary>The help, and the reference documentation that the same commands give.</summary>
[UnitTest]
public class HelpTests
{
    private static readonly CommandLineTool Tool = Create(TextWriter.Null);

    // What to read besides the options.
    private static readonly Dictionary<string, string> Guides = new()
    {
        ["compile"] = "The [SDK](project-file.md) runs it when you build a project: you do not need it yourself.",
        ["extract"] = "What the package has, and what it does not have: [Read a database](../guides/extracting.md).",
        ["import"] = "What it writes: [Import a database](../guides/importing.md).",
        ["update-project"] = "Its ids come from `pgdt compare` with the same `--source`, the project as `--target` and the same options. See [Import a database](../guides/importing.md#bring-a-project-in-line-with-a-database).",
        ["compare"] = "See [Compare two structures](../guides/comparing.md).",
        ["script"] = "See [Deploy to a database](../guides/deploying.md). Every option of a [publish profile](publish-profile.md) is also an option here: `lockTimeout` is `--lock-timeout`.",
        ["report"] = "See [Deploy to a database](../guides/deploying.md). The options that `script` also has mean the same.",
        ["publish"] = "See [Deploy to a database](../guides/deploying.md). The options that `script` also has mean the same.",
        ["refactor rename"] = "See [Rename an object](../guides/renaming.md).",
        ["refactor list"] = "See [Rename an object](../guides/renaming.md).",
        ["refactor prune"] = "It needs `--before` or `--all`. See [Rename an object](../guides/renaming.md).",
        ["catalog extract"] = "See [Extensions and catalogs](../guides/extensions-and-catalogs.md).",
        ["version"] = "`pgdt --version` does the same.",
    };

    public static TheoryData<string> Names => new(Tool.Commands.Select(command => command.Name).Append(""));

    [Theory]
    [MemberData(nameof(Names))]
    public void The_help_changes_only_when_someone_decides_it(string command)
    {
        var english = Help(command, "en");
        var pseudo = Help(command, PseudoLocale.Culture.Name);

        Snapshot.Text(english, Variant(command));
        Snapshot.Text(pseudo, Variant(command) + ".pseudo");
        Names(pseudo).Should().Equal(Names(english), "nobody translates what to type");

        static string Variant(string command) => command.Length == 0 ? "all" : command.Replace(' ', '-');

        static IEnumerable<string> Names(string help) => help.Split('\n').Where(line => line.StartsWith("  ", StringComparison.Ordinal)).Select(line => line[..Math.Min(46, line.Length)].TrimEnd());
    }

    [Fact]
    public void The_reference_is_up_to_date()
    {
        var path = Path.Combine(RepositoryRoot(), "docs", "user", "reference", "cli.md");
        var expected = WriteReference();
        if (Environment.GetEnvironmentVariable(Snapshot.AcceptEnvironmentVariable) == "1")
        {
            File.WriteAllText(path, expected);
        }

        File.ReadAllText(path).ReplaceLineEndings("\n").Should().Be(expected, "docs/user/reference/cli.md comes from the commands: run this test with PGDT_ACCEPT_SNAPSHOTS=1 to write it again");
    }

    private static string WriteReference()
    {
        var text = new StringBuilder("""
            <!-- A test writes this page from the commands: see docs/agents/cli.md. Change them, and not the page. -->
            # Command line

            ```
            pgdt <command> [options]
            ```

            `pgdt --help` lists the commands, and `pgdt <command> --help` the options of a command. An option is written `--name value` or `--name=value`. When `[=true|false]` is there, the name alone means `true`.

            The names, the [formats](output-formats.md) and the exit codes stay the same in all versions 1.x. The language never changes them.

            ## Commands

            | Command | |
            |---|---|

            """.ReplaceLineEndings("\n"));
        foreach (var command in Tool.Commands)
        {
            text.Append(CultureInfo.InvariantCulture, $"| [`{command.Name}`](#{command.Name.Replace(' ', '-')}) | {Cell(command.Description)} |\n");
        }

        text.Append("\n## Options of all commands\n\n");
        WriteOptions(null, CommandLineTool.CommonOptionsOf(null));
        text.Append("""

            Results go to the standard output. Errors, warnings and what a command says while it works go to the standard error, except in the format `text`, where the progress is the result.

            PGDT sends nothing to anyone: no telemetry, and no check for a new version.

            ## Exit codes

            | Code | Meaning |
            |---|---|
            | 0 | The command did its work. There can be warnings |
            | 1 | The project has errors |
            | 2 | `compare --fail-on-diff` found differences |
            | 3 | `publish` would destroy data, and changed nothing |
            | 4 | The command could not work: wrong arguments, no connection, a file that cannot be written |

            """.ReplaceLineEndings("\n"));
        foreach (var command in Tool.Commands)
        {
            var usage = string.Join(' ', ["pgdt", command.Name, .. command.Required.Select(option => option.Usage), .. command.Options.Length > command.Required.Length ? ["[options]"] : Array.Empty<string>()]);
            text.Append(CultureInfo.InvariantCulture, $"\n## {command.Name}\n\n```\n{usage}\n```\n\n{Render(command.Description)} {Guides[command.Name]}\n");
            if (!command.Options.IsEmpty)
            {
                text.Append('\n');
                WriteOptions(command, command.Options);
            }

            var schema = $"{command.Name.Replace(' ', '-')}-result.schema.json";
            File.Exists(Path.Combine(RepositoryRoot(), "docs", "schemas", schema)).Should().BeTrue();
            text.Append(CultureInfo.InvariantCulture, $"\nFormats: {string.Join(", ", command.Formats.Select(format => $"`{format.ToString().ToLowerInvariant()}`"))}. JSON: [{schema}](../../schemas/{schema}).\n");
        }

        return text.ToString();

        void WriteOptions(Command? command, IEnumerable<CommandOption> options)
        {
            text.Append("| Option | Meaning |\n|---|---|\n");
            foreach (var option in options)
            {
                text.Append(CultureInfo.InvariantCulture, $"| `{option.Usage.Replace("|", "\\|", StringComparison.Ordinal)}` | {(command?.Required.Contains(option) == true ? "**Required.** " : "")}{Cell(option.Description)} |\n");
            }
        }

        static string Cell(Message message) => Render(message).Replace("|", "\\|", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal);

        static string Render(Message message) => ProductAssemblies.Render(message);
    }

    private static string Help(string command, string language)
    {
        using var output = new StringWriter { NewLine = "\n" };
        Create(output, language).Run([.. command.Split(' ', StringSplitOptions.RemoveEmptyEntries), "--help"], TestContext.Current.CancellationToken)
            .Should().Be(ExitCode.Success);
        return output.ToString();
    }

    private static CommandLineTool Create(TextWriter output, string? language = null) =>
        new(output, TextWriter.Null, TextReader.Null, "/", name => name == CommandLineTool.LanguageVariable ? language : null);

    private static string RepositoryRoot([System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));
}
