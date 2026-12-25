using System.Collections.Immutable;
using System.Text;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Options;
using PGDT.Elements;

namespace PGDT.Cli;

/// <summary><c>pgdt compare</c>.</summary>
internal sealed partial class CommandLineTool
{
    private static readonly CommandOption Source = new("--source", "<side>", CliMessages.HelpOptionSource());
    private static readonly CommandOption Target = new("--target", "<side>", CliMessages.HelpOptionTarget());
    private static readonly CommandOption Format = new("--format", "text|json|markdown", CliMessages.HelpOptionFormat());
    private static readonly CommandOption Report = new("--output", "<path>", CliMessages.HelpOptionReport());
    private static readonly CommandOption FailOnDifferences = new("--fail-on-diff", null, CliMessages.HelpOptionFailOnDiff());
    private static readonly CommandOption PasswordsFromInput = new("--password-stdin", null, CliMessages.HelpOptionPasswordsStdin());

    private static readonly OptionRegistry AllOptions = new(LoadAssemblies());

    /// <summary>The options of the comparison and of the deployment, those of the element kinds included.</summary>
    private static readonly ImmutableArray<(OptionDefinition Definition, CommandOption Option)> OptionFlags =
        [.. AllOptions.Options.Values.Select(option => (option, new CommandOption(option.FlagName, ValueOf(option), option.Description) { ImpliedValue = option is OptionDefinition<bool> ? "true" : null }))];

    private static IEnumerable<CommandOption> FlagsOf(OptionScope scope) => OptionFlags.Where(flag => flag.Definition.Scope == scope).Select(flag => flag.Option);

    private static string ValueOf(OptionDefinition option) => option switch
    {
        OptionDefinition<bool> => "true|false",
        OptionDefinition<int> => "<number>",
        OptionDefinition<ImmutableArray<string>> => "<a,b>",
        _ => string.Join('|', option.Choices),
    };

    private ExitCode Compare(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics)
    {
        var values = invocation.Values;
        var problems = new DiagnosticBag();
        var result = ReadOptions(values, OptionSet.Default, problems) is { } options && CheckFormat(values, problems)
            ? CompareAsync(invocation, options, problems).GetAwaiter().GetResult()
            : ExitCode.ToolFailure;
        diagnostics = problems.ToImmutable();
        return result;
    }

    private async Task<ExitCode> CompareAsync(Invocation invocation, OptionSet options, DiagnosticBag problems)
    {
        var (values, culture, _) = invocation;
        var loader = CreateLoader(invocation, problems);
        var target = new SideRequest(values[Target], loader.IsDatabase(values[Target]));
        await using var sides = await LoadAsync(invocation, loader, target);
        if (sides is null)
        {
            return loader.HasProjectErrors ? ExitCode.ProjectErrors : ExitCode.ToolFailure;
        }

        var comparison = sides.Compare(options);
        problems.AddRange(comparison.Diagnostics);
        var report = new ComparisonReport(_catalog, culture, sides.Source.Side, sides.Target.Side, comparison);
        var result = WriteResult(values, problems, values.GetValueOrDefault(Format) switch
        {
            "json" => report.ToJson(),
            "markdown" => report.ToMarkdown(),
            _ => report.ToText(),
        });
        return result == ExitCode.Success && values.ContainsKey(FailOnDifferences) && !comparison.Differences.IsEmpty ? ExitCode.DifferencesFound : result;
    }

    private SideLoader CreateLoader(Invocation invocation, DiagnosticBag problems) =>
        new(_currentDirectory, _environment, invocation.Culture, _error, problems, invocation.CancellationToken);

    /// <summary>Reads both sides.</summary>
    /// <returns><see langword="null"/> after a Diagnostic.</returns>
    private async Task<LoadedSides?> LoadAsync(Invocation invocation, SideLoader loader, SideRequest target)
    {
        // Passwords first: a command that waits for one after a long build looks blocked.
        var source = invocation.Values[Source];
        var hasPasswords = invocation.Values.ContainsKey(PasswordsFromInput);
        var sourcePassword = hasPasswords && loader.IsDatabase(source) ? _input.ReadLine() ?? "" : null;
        var targetPassword = hasPasswords && target.IsDatabase ? _input.ReadLine() ?? "" : null;
        if (await loader.LoadAsync(source, sourcePassword) is not { } loadedSource)
        {
            return null;
        }

        LoadedSide? loadedTarget = null;
        try
        {
            loadedTarget = await (target.IsDatabase ? loader.LoadDatabaseAsync(target.Text, targetPassword) : loader.LoadAsync(target.Text, null));
            return loadedTarget is null ? null : new(loadedSource, loadedTarget);
        }
        finally
        {
            if (loadedTarget is null)
            {
                await loadedSource.DisposeAsync();
            }
        }
    }

    /// <summary>The options with those of the command line.</summary>
    /// <returns><see langword="null"/> after a Diagnostic.</returns>
    private static OptionSet? ReadOptions(IReadOnlyDictionary<CommandOption, string> values, OptionSet options, DiagnosticBag problems)
    {
        foreach (var (definition, option) in OptionFlags)
        {
            if (values.TryGetValue(option, out var text))
            {
                if (options.WithText(definition, text) is not { } changed)
                {
                    problems.Add(new(WrongArguments, null, CliMessages.PGDT0004(CliMessages.UsageValue(option.Name, text))));
                    return null;
                }

                options = changed;
            }
        }

        // A word that means nothing would leave out nothing, and nobody would know.
        if (options.Get(ComparisonOptions.ExcludeObjectTypes).FirstOrDefault(kind => !ElementKinds.All.Kinds.Any(known => known.Id.Equals(kind, StringComparison.OrdinalIgnoreCase))) is { } unknown)
        {
            problems.Add(new(WrongArguments, null, CliMessages.PGDT0004(CliMessages.UsageValue(ComparisonOptions.ExcludeObjectTypes.FlagName, unknown))));
            return null;
        }

        return options;
    }

    private static bool CheckFormat(IReadOnlyDictionary<CommandOption, string> values, DiagnosticBag problems)
    {
        if (values.GetValueOrDefault(Format, "text") is not ("text" or "json" or "markdown") and var format)
        {
            problems.Add(new(WrongArguments, null, CliMessages.PGDT0004(CliMessages.UsageValue(Format.Name, format))));
            return false;
        }

        return true;
    }

    /// <summary>Writes what a command gives, to a file or to the screen.</summary>
    private ExitCode WriteResult(IReadOnlyDictionary<CommandOption, string> values, DiagnosticBag problems, string result)
    {
        if (!values.TryGetValue(Report, out var path))
        {
            _output.Write(result);
            return ExitCode.Success;
        }

        var written = ImmutableArray<Diagnostic>.Empty;
        var exitCode = WriteFile(Encoding.UTF8.GetBytes(result), Path.GetFullPath(path, _currentDirectory), ref written);
        problems.AddRange(written);
        return exitCode;
    }

    /// <summary>A side to read.</summary>
    /// <param name="Text">What the user typed, or a connection string from elsewhere.</param>
    /// <param name="IsDatabase">Whether it is a connection string.</param>
    private sealed record SideRequest(string Text, bool IsDatabase);

    /// <summary>Both sides.</summary>
    private sealed record LoadedSides(LoadedSide Source, LoadedSide Target) : IAsyncDisposable
    {
        public ModelComparison Compare(OptionSet options) => ModelComparer.Compare(
            ElementKinds.All, Source.Model, Target.Model, options, Source.Refactorlog, isSourceDatabase: Source.Database is not null, isTargetDatabase: Target.Database is not null);

        public async ValueTask DisposeAsync()
        {
            await Source.DisposeAsync();
            await Target.DisposeAsync();
        }
    }
}
