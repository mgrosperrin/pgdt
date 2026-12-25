using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using PGDT.Catalogs;
using PGDT.Comparison;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Database;
using PGDT.Deployment;
using PGDT.Elements;
using PGDT.Elements.Extensions;
using PGDT.Package;
using PGDT.Refactoring;

namespace PGDT.Cli;

/// <summary>What a command tells the program that started it. The numbers never change.</summary>
internal enum ExitCode
{
    /// <summary>Everything went well.</summary>
    Success = 0,

    /// <summary>The project has errors.</summary>
    ProjectErrors = 1,

    /// <summary>There are differences, and the user asked to know it.</summary>
    DifferencesFound = 2,

    /// <summary>The deployment would destroy data, and nothing was changed.</summary>
    DataLossBlocked = 3,

    /// <summary>The command could not do its work.</summary>
    ToolFailure = 4,
}

/// <summary>
/// The commands, without the process around them. This is where Messages become text, in the language that the caller
/// chose: nothing below knows it.
/// </summary>
internal sealed partial class CommandLineTool
{
    public const string LanguageVariable = "PGDT_UI_LANGUAGE";

    /// <summary>PGDT0004: the arguments are wrong.</summary>
    public static readonly DiagnosticDescriptor WrongArguments = new("PGDT0004", DiagnosticSeverity.Error);

    /// <summary>PGDT0005: a bug.</summary>
    public static readonly DiagnosticDescriptor InternalError = new("PGDT0005", DiagnosticSeverity.Error);

    /// <summary>PGDT0006: the disk refuses the result.</summary>
    public static readonly DiagnosticDescriptor UnwritableOutput = new("PGDT0006", DiagnosticSeverity.Error);

    private static readonly CommandOption Manifest = new("--manifest", "<path>", CliMessages.HelpOptionManifest());
    private static readonly CommandOption DiagnosticsFormat = new("--diagnostics-format", "text|json", CliMessages.HelpOptionDiagnosticsFormat());
    private static readonly CommandOption Locale = new("--locale", "<tag>", CliMessages.HelpOptionLocale());
    private static readonly CommandOption Help = new("--help", null, CliMessages.HelpOptionHelp());
    private static readonly CommandOption Connection = new("--connection", "<string>", CliMessages.HelpOptionConnection());
    private static readonly CommandOption PasswordFromInput = new("--password-stdin", null, CliMessages.HelpOptionPasswordStdin());
    private static readonly CommandOption Output = new("--output", "<path>", CliMessages.HelpOptionOutput());
    private static readonly CommandOption Schemas = new("--include-schemas", "<a,b>", CliMessages.HelpOptionIncludeSchemas());
    private static readonly CommandOption ExcludedSchemas = new("--exclude-schemas", "<a,b>", CliMessages.HelpOptionExcludeSchemas());
    private static readonly ImmutableArray<CommandOption> CommonOptions = [DiagnosticsFormat, Locale, Help];

    private readonly MessageCatalog _catalog = new(LoadAssemblies());
    private readonly ImmutableArray<Command> _commands;
    private readonly TextWriter _output;
    private readonly TextWriter _error;
    private readonly TextReader _input;
    private readonly string _currentDirectory;
    private readonly Func<string, string?> _environment;

    /// <summary>Creates the tool for one process.</summary>
    /// <param name="output">For results.</param>
    /// <param name="error">For Diagnostics.</param>
    /// <param name="input">For a password.</param>
    /// <param name="currentDirectory">Where relative paths start.</param>
    /// <param name="environment">Gives the value of an environment variable.</param>
    public CommandLineTool(TextWriter output, TextWriter error, TextReader input, string currentDirectory, Func<string, string?> environment)
    {
        (_output, _error, _input, _currentDirectory, _environment) = (output, error, input, currentDirectory, environment);
        _commands =
        [
            new("compile", CliMessages.HelpCommandCompile(), [Manifest], [Manifest], Compile),
            new("extract", CliMessages.HelpCommandExtract(), [Output, Connection, PasswordFromInput, Schemas, ExcludedSchemas], [Output], Extract),
            new("compare", CliMessages.HelpCommandCompare(), [Source, Target, Format, Report, FailOnDifferences, PasswordsFromInput, .. FlagsOf(OptionScope.Comparison)], [Source, Target], Compare),
            new("script", CliMessages.HelpCommandScript(), [ScriptOutput, .. DeploymentCommandOptions], [Source], Script),
            new("report", CliMessages.HelpCommandReport(), [Format, Report, .. DeploymentCommandOptions], [Source], ReportDeployment),
            new("publish", CliMessages.HelpCommandPublish(), [DryRun, .. DeploymentCommandOptions], [Source], Publish),
            .. CreateRefactorCommands(this),
        ];
    }

    /// <summary>Runs a command.</summary>
    public ExitCode Run(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        // Until the arguments are read, only the environment tells the language.
        var culture = FindCulture(_environment(LanguageVariable)) ?? CultureInfo.InvariantCulture;
        var asJson = false;
        try
        {
            if (arguments is [] or ["--help" or "-h" or "help", ..])
            {
                WriteHelp(culture);
                return arguments.Count == 0 ? ExitCode.ToolFailure : ExitCode.Success;
            }

            // The common options count even when the command is wrong: they tell how to say it.
            var command = _commands.FirstOrDefault(command => arguments.Take(command.Words).SequenceEqual(command.Name.Split(' ')));
            var typed = _commands.Any(other => other.Words > 1 && other.Name.Split(' ')[0] == arguments[0]) ? string.Join(' ', arguments.Take(2)) : arguments[0];
            var values = CommandArguments.Read([.. arguments.Skip(command?.Words ?? 1)], [.. command?.Options ?? [], .. CommonOptions], out var problem);
            if (values.TryGetValue(Locale, out var tag))
            {
                culture = FindCulture(tag) ?? culture;
                problem ??= FindCulture(tag) is null ? CliMessages.UsageValue(Locale.Name, tag) : null;
            }

            var format = values.GetValueOrDefault(DiagnosticsFormat, "text");
            asJson = format == "json";
            problem = command is null ? typed.Any(character => character is '=' or ':') ? CliMessages.UsageArgument() : CliMessages.UsageCommand(typed)
                : problem ?? (format is not ("text" or "json") ? CliMessages.UsageValue(DiagnosticsFormat.Name, format) : null);
            if (problem is null && values.ContainsKey(Help))
            {
                WriteHelp(culture, command);
                return ExitCode.Success;
            }

            problem ??= command!.Required.FirstOrDefault(option => !values.ContainsKey(option)) is { } missing ? CliMessages.UsageMissing(missing.Name) : null;
            if (problem is not null)
            {
                Write([new(WrongArguments, null, CliMessages.PGDT0004(problem))], asJson, culture);
                return ExitCode.ToolFailure;
            }

            var result = command!.Run(new(values, culture, cancellationToken), out var diagnostics);
            Write(diagnostics, asJson, culture);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExitCode.ToolFailure;
        }
        catch (Exception exception)
        {
            Write([new(InternalError, null, CliMessages.PGDT0005(exception.Message.TrimEnd('.')))], asJson, culture);
            _error.WriteLine(exception.StackTrace);
            return ExitCode.ToolFailure;
        }
    }

    private ExitCode Compile(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics)
    {
        var (values, _, cancellationToken) = invocation;
        var problems = new DiagnosticBag();
        var path = values[Manifest];
        var manifest = BuildManifest.Read(Path.GetFullPath(path, _currentDirectory), path, problems);
        if (manifest is null)
        {
            diagnostics = problems.ToImmutable();
            return ExitCode.ToolFailure;
        }

        var project = manifest.Load(ElementKinds.All, problems, cancellationToken);
        var result = project.Compilation.GetResult(cancellationToken);
        problems.AddRange(result.Diagnostics);
        diagnostics = problems.ToImmutable(manifest.Options.Diagnostics);
        return diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            ? ExitCode.ProjectErrors
            : WritePackage(project.ToPackage(result), manifest.OutputPath, ref diagnostics);
    }

    private ExitCode Extract(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics)
    {
        var (values, _, cancellationToken) = invocation;
        var problems = new DiagnosticBag();

        // Reading everything is not what the user asked for.
        if (new[] { Schemas, ExcludedSchemas }.FirstOrDefault(option => values.ContainsKey(option) && Names(values, option).IsEmpty) is { } empty)
        {
            diagnostics = [new(WrongArguments, null, CliMessages.PGDT0004(CliMessages.UsageValue(empty.Name, values[empty])))];
            return ExitCode.ToolFailure;
        }

        var password = values.ContainsKey(PasswordFromInput) ? _input.ReadLine() ?? "" : null;
        var options = new DatabaseReadOptions(Names(values, Schemas), Names(values, ExcludedSchemas));
        var snapshot = ReadAsync().GetAwaiter().GetResult();
        diagnostics = problems.ToImmutable();
        if (snapshot is null)
        {
            return ExitCode.ToolFailure;
        }

        var path = Path.GetFullPath(values[Output], _currentDirectory);
        var package = new PackageContent
        {
            Name = Path.GetFileNameWithoutExtension(path),
            Version = "1.0.0",
            PostgresVersion = snapshot.PostgresVersion,
            ServerVersion = snapshot.ServerVersion,
            SearchPath = ["public"],
            Model = snapshot.Model,
            References =
            [
                .. snapshot.Model.Elements
                    .Where(element => element.Id.Kind == ExtensionKind.KindId && element.Id.Name.Name != CatalogPacks.DefaultExtension)
                    .Select(element => new PackageReference(PackageReferenceKind.Extension, element.Id.Name.Name, element.Get(ExtensionKind.Version))),
            ],
        };
        return WritePackage(package, path, ref diagnostics);

        async Task<DatabaseSnapshot?> ReadAsync()
        {
            await using var database = DatabaseConnection.Create(values.GetValueOrDefault(Connection), password, _environment, problems);
            return database is null ? null : await DatabaseReader.ReadAsync(database, ElementKinds.All, options, problems, cancellationToken);
        }

        static ImmutableArray<string> Names(IReadOnlyDictionary<CommandOption, string> values, CommandOption option) =>
            [.. values.GetValueOrDefault(option, "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }

    private static ExitCode WritePackage(PackageContent package, string path, ref ImmutableArray<Diagnostic> diagnostics) =>
        WriteFile(PackageWriter.Write(package), path, ref diagnostics);

    private static ExitCode WriteFile(byte[] content, string path, ref ImmutableArray<Diagnostic> diagnostics)
    {
        // A reader never sees half a file.
        var temporary = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temporary, content);
            File.Move(temporary, path, overwrite: true);
            return ExitCode.Success;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DeleteIfPossible(temporary);
            diagnostics = [.. diagnostics, new(UnwritableOutput, null, CliMessages.PGDT0006(path))];
            return ExitCode.ToolFailure;
        }
    }

    private static void DeleteIfPossible(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The user already learns that the disk refuses the result.
        }
    }

    private void Write(ImmutableArray<Diagnostic> diagnostics, bool asJson, CultureInfo culture)
    {
        var formatter = new DiagnosticFormatter(_catalog, culture);
        if (asJson)
        {
            _error.Write(formatter.ToJson(diagnostics));
            return;
        }

        foreach (var diagnostic in diagnostics)
        {
            _error.WriteLine(formatter.ToMSBuild(diagnostic));
        }
    }

    /// <summary>The help of a command, or of the whole tool.</summary>
    private void WriteHelp(CultureInfo culture, Command? command = null)
    {
        var usage = command is null ? "pgdt <command>" : string.Join(' ', ["pgdt", command.Name, .. command.Required.Select(option => $"{option.Name} {option.Value}")]);
        _output.WriteLine(Text(CliMessages.HelpUsage(usage)));
        _output.WriteLine();
        if (command is null)
        {
            WriteList(CliMessages.HelpCommands(), _commands.Select(item => (item.Name, item.Description)));
            _output.WriteLine();
        }
        else
        {
            _output.WriteLine(Text(command.Description));
            _output.WriteLine();
        }

        WriteList(CliMessages.HelpOptions(), (command?.Options ?? []).Concat(CommonOptions).Select(option => (option.Usage, option.Description)));

        void WriteList(Message title, IEnumerable<(string Name, Message Description)> items)
        {
            _output.WriteLine(Text(title));
            foreach (var (name, description) in items)
            {
                _output.WriteLine($"  {name,-44}{Text(description)}");
            }
        }

        string Text(Message message) => _catalog.Render(message, culture);
    }

    /// <summary>English when there is no translation; <see langword="null"/> when the tag is not a language.</summary>
    private static CultureInfo? FindCulture(string? tag)
    {
        if (string.IsNullOrEmpty(tag))
        {
            return null;
        }

        try
        {
            return tag.Equals(PseudoLocale.Culture.Name, StringComparison.OrdinalIgnoreCase) ? PseudoLocale.Culture : CultureInfo.GetCultureInfo(tag);
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }

    private static IEnumerable<Assembly> LoadAssemblies() =>
        [typeof(CommandLineTool).Assembly, typeof(ElementKinds).Assembly, typeof(ProjectCompilation).Assembly, typeof(PackageWriter).Assembly, typeof(DatabaseReader).Assembly, typeof(ModelComparer).Assembly, typeof(DeploymentPlanner).Assembly, typeof(RenameEngine).Assembly, typeof(Model).Assembly];
}
