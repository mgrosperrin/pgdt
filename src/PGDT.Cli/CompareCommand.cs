using System.Collections.Immutable;
using System.Text;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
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

    /// <summary>The options of the comparison, those of the element kinds included.</summary>
    private static readonly ImmutableArray<(OptionDefinition Definition, CommandOption Option)> ComparisonFlags =
    [
        .. new OptionRegistry(LoadAssemblies()).Options.Values.Where(option => option.Scope == OptionScope.Comparison).Select(option =>
            (option, new CommandOption(option.FlagName, option is OptionDefinition<bool> ? null : option is OptionDefinition<ImmutableArray<string>> ? "<a,b>" : "<value>", option.Description))),
    ];

    private ExitCode Compare(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics)
    {
        var (values, culture, cancellationToken) = invocation;
        var problems = new DiagnosticBag();
        var format = values.GetValueOrDefault(Format, "text");
        if (format is not ("text" or "json" or "markdown"))
        {
            return Refuse(CliMessages.UsageValue(Format.Name, format), out diagnostics);
        }

        var options = OptionSet.Default;
        foreach (var (definition, option) in ComparisonFlags)
        {
            if (values.TryGetValue(option, out var text))
            {
                if (options.WithText(definition, option.Value is null ? "true" : text) is not { } changed)
                {
                    return Refuse(CliMessages.UsageValue(option.Name, text), out diagnostics);
                }

                options = changed;
            }
        }

        // A word that means nothing would leave out nothing, and nobody would know.
        if (options.Get(ComparisonOptions.ExcludeObjectTypes).FirstOrDefault(kind => !ElementKinds.All.Kinds.Any(known => known.Id.Equals(kind, StringComparison.OrdinalIgnoreCase))) is { } unknown)
        {
            return Refuse(CliMessages.UsageValue(ComparisonOptions.ExcludeObjectTypes.FlagName, unknown), out diagnostics);
        }

        var loader = new SideLoader(_currentDirectory, _environment, culture, _error, problems, cancellationToken);
        var (source, target) = LoadAsync().GetAwaiter().GetResult();
        if (source is null || target is null)
        {
            diagnostics = problems.ToImmutable();
            return loader.HasProjectErrors ? ExitCode.ProjectErrors : ExitCode.ToolFailure;
        }

        var comparison = ModelComparer.Compare(ElementKinds.All, source.Model, target.Model, options, isSourceDatabase: source.IsDatabase, isTargetDatabase: target.IsDatabase);
        problems.AddRange(comparison.Diagnostics);
        diagnostics = problems.ToImmutable();
        var report = new ComparisonReport(_catalog, culture, source.Side, target.Side, comparison);
        var result = format switch
        {
            "json" => report.ToJson(),
            "markdown" => report.ToMarkdown(),
            _ => report.ToText(),
        };
        if (!values.TryGetValue(Report, out var path))
        {
            _output.Write(result);
        }
        else if (WriteFile(Encoding.UTF8.GetBytes(result), Path.GetFullPath(path, _currentDirectory), ref diagnostics) is var written and not ExitCode.Success)
        {
            return written;
        }

        return values.ContainsKey(FailOnDifferences) && !comparison.Differences.IsEmpty ? ExitCode.DifferencesFound : ExitCode.Success;

        // Passwords first: a command that waits for one after a long build looks blocked.
        async Task<(LoadedSide? Source, LoadedSide? Target)> LoadAsync()
        {
            var sides = new[] { values[Source], values[Target] }
                .Select(side => (Side: side, Password: values.ContainsKey(PasswordsFromInput) && loader.IsDatabase(side) ? _input.ReadLine() ?? "" : null)).ToArray();
            var source = await loader.LoadAsync(sides[0].Side, sides[0].Password);
            return (source, source is null ? null : await loader.LoadAsync(sides[1].Side, sides[1].Password));
        }

        static ExitCode Refuse(Message problem, out ImmutableArray<Diagnostic> diagnostics)
        {
            diagnostics = [new(WrongArguments, null, CliMessages.PGDT0004(problem))];
            return ExitCode.ToolFailure;
        }
    }
}
