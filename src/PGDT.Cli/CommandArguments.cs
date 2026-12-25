using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;

namespace PGDT.Cli;

/// <summary>An option of a command.</summary>
/// <param name="Name">With its dashes.</param>
/// <param name="Value">What to put after it, for the help; <see langword="null"/> when it takes nothing.</param>
/// <param name="Description">What it does.</param>
internal sealed record CommandOption(string Name, string? Value, Message Description)
{
    /// <summary>The value when there is only the name. Another one then needs <c>=</c>, as in <c>--ignore-comments=false</c>.</summary>
    public string? ImpliedValue { get; init; }

    /// <summary>Whether it can be there several times. Its values are then in <see cref="CommandArguments.Separator"/>.</summary>
    public bool IsRepeatable { get; init; }

    /// <summary>Whether its value is the file that gets the result, in the format that the user wants.</summary>
    public bool HasResult { get; init; }

    /// <summary>Whether the command is about the file that it names, if it names one.</summary>
    public bool IsSubject { get; init; }

    /// <summary>Two commands can describe the same option in other words.</summary>
    public bool Equals(CommandOption? other) => Name == other?.Name;

    /// <inheritdoc />
    public override int GetHashCode() => Name.GetHashCode(StringComparison.Ordinal);

    /// <summary>How to write it, for the help.</summary>
    public string Usage => ImpliedValue is not null ? $"{Name}[={Value}]" : Value is not null ? $"{Name} {Value}" : Name;
}

/// <summary>How a command writes its result.</summary>
internal enum OutputFormat
{
    /// <summary>For people.</summary>
    Text,

    /// <summary>For programs: one document, with the Diagnostics.</summary>
    Json,

    /// <summary>For a comment on a pull request.</summary>
    Markdown,

    /// <summary>The Diagnostics, for tools that show the problems of code.</summary>
    Sarif,
}

/// <summary>How much a command says besides its result.</summary>
internal enum Verbosity
{
    /// <summary>Only errors.</summary>
    Quiet,

    /// <summary>Also warnings, and what it does.</summary>
    Normal,

    /// <summary>Also what it runs.</summary>
    Detailed,
}

/// <summary>What the user asked for.</summary>
/// <param name="Values">The options that are there, with their values.</param>
/// <param name="Culture">The language of the texts.</param>
/// <param name="CancellationToken">Stops the work.</param>
internal sealed record Invocation(IReadOnlyDictionary<CommandOption, string> Values, CultureInfo Culture, CancellationToken CancellationToken)
{
    /// <summary>The format of the result.</summary>
    public OutputFormat Format { get; init; }

    /// <summary>How much to say.</summary>
    public Verbosity Verbosity { get; init; } = Verbosity.Normal;

    /// <summary>What the command gives.</summary>
    public CommandResult Result { get; } = new();
}

/// <summary>What a command gives, in each format. The tool writes the one that the user wants.</summary>
internal sealed class CommandResult
{
    /// <summary>For people. Without it, nothing is written.</summary>
    public Func<string>? Text { get; set; }

    /// <summary>For a comment on a pull request.</summary>
    public Func<string>? Markdown { get; set; }

    /// <summary>Where the relative paths of the Diagnostics start. Without it: the current folder.</summary>
    public string? BaseDirectory { get; set; }

    /// <summary>Writes the properties of the document, without <c>schemaVersion</c> and <c>diagnostics</c>, which all have.</summary>
    public Action<Utf8JsonWriter>? Json { get; set; }
}

/// <summary>Does the work of a command, and says what is wrong.</summary>
internal delegate ExitCode CommandAction(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics);

/// <summary>A command.</summary>
/// <param name="Name">What to type: one word, or two.</param>
/// <param name="Description">What it does.</param>
/// <param name="Options">Its own options, without those of all commands. A required one comes first in the help.</param>
/// <param name="Required">Those that it cannot work without.</param>
/// <param name="Run">What it does.</param>
internal sealed record Command(string Name, Message Description, ImmutableArray<CommandOption> Options, ImmutableArray<CommandOption> Required, CommandAction Run)
{
    /// <summary>How many words the name has.</summary>
    public int Words => Name.Split(' ').Length;

    /// <summary>Whether it writes a report that people can publish.</summary>
    public bool HasMarkdown { get; init; }

    /// <summary>The formats of its result.</summary>
    public ImmutableArray<OutputFormat> Formats =>
        HasMarkdown ? [OutputFormat.Text, OutputFormat.Json, OutputFormat.Markdown, OutputFormat.Sarif] : [OutputFormat.Text, OutputFormat.Json, OutputFormat.Sarif];
}

/// <summary>
/// Reads arguments, as <c>--name value</c> or <c>--name=value</c>. No library does it, because their messages follow
/// the language of the machine and not the one that the user asks PGDT for.
/// </summary>
internal static class CommandArguments
{
    /// <summary>What separates the values of a repeated option. No argument can have it.</summary>
    public const char Separator = '\0';

    /// <summary>Reads options.</summary>
    /// <param name="arguments">What comes after the name of the command.</param>
    /// <param name="options">The options that the command has.</param>
    /// <param name="problem">The first thing that is wrong.</param>
    public static IReadOnlyDictionary<CommandOption, string> Read(
        IReadOnlyList<string> arguments, ImmutableArray<CommandOption> options, out Message? problem)
    {
        var values = new Dictionary<CommandOption, string>();
        problem = null;
        for (var index = 0; index < arguments.Count; index++)
        {
            var parts = arguments[index].Split('=', 2);
            var option = options.FirstOrDefault(option => option.Name == parts[0]);

            // What does not have dashes, or comes after =, can be a piece of a connection string, with a password.
            if (option is null)
            {
                problem ??= parts[0].StartsWith("--", StringComparison.Ordinal) ? CliMessages.UsageOption(parts[0]) : CliMessages.UsageArgument();
            }
            else if (values.ContainsKey(option) && !option.IsRepeatable)
            {
                problem ??= CliMessages.UsageTwice(option.Name);
            }
            else if (option.Value is null && parts.Length > 1)
            {
                problem ??= CliMessages.UsageNoValue(option.Name);
            }
            else if (option.Value is null)
            {
                values[option] = "";
            }
            else if (parts.Length > 1 && parts[1].Length > 0)
            {
                Add(option, parts[1]);
            }
            else if (option.ImpliedValue is { } implied && parts.Length == 1)
            {
                values[option] = implied;
            }
            else if (parts.Length == 1 && index + 1 < arguments.Count
                && arguments[index + 1].Length > 0 && !arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                Add(option, arguments[++index]);
            }
            else
            {
                problem ??= CliMessages.UsageValueMissing(option.Name);
            }
        }

        return values;

        void Add(CommandOption option, string value) => values[option] = values.TryGetValue(option, out var others) ? others + Separator + value : value;
    }
}
