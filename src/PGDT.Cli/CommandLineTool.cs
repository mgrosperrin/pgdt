using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;
using Azure.Core;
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

    /// <summary>The version of the JSON of all commands. It changes when a reader of the previous version would be wrong.</summary>
    public const int JsonSchemaVersion = 1;

    /// <summary>PGDT0004: the arguments are wrong.</summary>
    public static readonly DiagnosticDescriptor WrongArguments = new("PGDT0004", DiagnosticSeverity.Error);

    /// <summary>PGDT0005: a bug.</summary>
    public static readonly DiagnosticDescriptor InternalError = new("PGDT0005", DiagnosticSeverity.Error);

    /// <summary>PGDT0006: the disk refuses the result.</summary>
    public static readonly DiagnosticDescriptor UnwritableOutput = new("PGDT0006", DiagnosticSeverity.Error);

    private static readonly CommandOption Manifest = new("--manifest", "<path>", CliMessages.HelpOptionManifest()) { IsSubject = true };
    private static readonly CommandOption Locale = new("--locale", "<tag>", CliMessages.HelpOptionLocale());
    private static readonly CommandOption Verbose = new("--verbosity", "quiet|normal|detailed", CliMessages.HelpOptionVerbosity());
    private static readonly CommandOption NoColor = new("--no-color", null, CliMessages.HelpOptionNoColor());
    private static readonly CommandOption Help = new("--help", null, CliMessages.HelpOptionHelp());
    private static readonly CommandOption Connection = new("--connection", "<string>", CliMessages.HelpOptionConnection());
    private static readonly CommandOption PasswordFromInput = new("--password-stdin", null, CliMessages.HelpOptionPasswordStdin());
    private static readonly CommandOption Authentication = new("--auth", "password|entra", CliMessages.HelpOptionAuth());
    private static readonly CommandOption Package = new("--output-file", "<path>", CliMessages.HelpOptionPackage());
    private static readonly CommandOption Schemas = new("--include-schemas", "<a,b>", CliMessages.HelpOptionIncludeSchemas());
    private static readonly CommandOption ExcludedSchemas = new("--exclude-schemas", "<a,b>", CliMessages.HelpOptionExcludeSchemas());
    private readonly MessageCatalog _catalog = new(LoadAssemblies());
    private readonly ImmutableArray<Command> _commands;
    private readonly TextWriter _output;
    private readonly TextWriter _error;
    private readonly TextReader _input;
    private readonly string _currentDirectory;
    private readonly Func<string, string?> _environment;
    private readonly bool _isErrorTerminal;
    private readonly Func<TokenCredential> _credential;

    /// <summary>Creates the tool for one process.</summary>
    /// <param name="output">For results.</param>
    /// <param name="error">For Diagnostics.</param>
    /// <param name="input">For a password.</param>
    /// <param name="currentDirectory">Where relative paths start.</param>
    /// <param name="environment">Gives the value of an environment variable.</param>
    /// <param name="isErrorTerminal">Whether a person reads the Diagnostics on a screen, which can have colors.</param>
    /// <param name="credential">What gives tokens of Microsoft Entra ID, or nothing for the usual ways.</param>
    public CommandLineTool(
        TextWriter output, TextWriter error, TextReader input, string currentDirectory, Func<string, string?> environment,
        bool isErrorTerminal = false, Func<TokenCredential>? credential = null)
    {
        (_output, _error, _input, _currentDirectory, _environment, _isErrorTerminal) = (output, error, input, currentDirectory, environment, isErrorTerminal);
        _credential = credential ?? EntraToken.CreateCredential;
        _commands =
        [
            new("compile", CliMessages.HelpCommandCompile(), [Manifest], [Manifest], Compile),
            new("extract", CliMessages.HelpCommandExtract(), [Package, Connection, Authentication, PasswordFromInput, Schemas, ExcludedSchemas], [Package], Extract),
            new("import", CliMessages.HelpCommandImport(), [Folder, Connection, Authentication, PasswordFromInput, ProjectName, Layout, Schemas, ExcludedSchemas, .. ImportFlags], [Folder], Import),
            new("update-project", CliMessages.HelpCommandUpdateProject(), [Project, Source, Include, Exclude, SelectionFile, PreviewOnly, Yes, Authentication, PasswordFromInput, .. FlagsOf(OptionScope.Comparison)], [Project, Source], UpdateProject),
            new("compare", CliMessages.HelpCommandCompare(), [Source, Target, Report, FailOnDifferences, WithScripts, Authentication, PasswordsFromInput, .. FlagsOf(OptionScope.Comparison)], [Source, Target], Compare) { HasMarkdown = true },
            new("script", CliMessages.HelpCommandScript(), [ScriptOutput, .. DeploymentCommandOptions], [Source], Script),
            new("report", CliMessages.HelpCommandReport(), [Report, .. DeploymentCommandOptions], [Source], ReportDeployment) { HasMarkdown = true },
            new("publish", CliMessages.HelpCommandPublish(), [DryRun, .. DeploymentCommandOptions], [Source], Publish),
            .. CreateRefactorCommands(this),
            new("catalog extract", CliMessages.HelpCommandCatalogExtract(), [ExtensionName, Pack, Connection, Authentication, PasswordFromInput], [ExtensionName, Pack], ExtractCatalog),
            new("version", CliMessages.HelpCommandVersion(), [], [], ShowVersion),
        ];
    }

    /// <summary>The commands, for the reference documentation.</summary>
    internal ImmutableArray<Command> Commands => _commands;

    /// <summary>The options that all commands have.</summary>
    internal static ImmutableArray<CommandOption> CommonOptionsOf(Command? command) => [Output(command), Verbose, NoColor, Locale, Help];

    private static CommandOption Output(Command? command) =>
        new("--output", string.Join('|', (command?.Formats ?? Enum.GetValues<OutputFormat>().ToImmutableArray()).Select(NameOf)),
            command?.HasMarkdown == false ? CliMessages.HelpOptionOutput() : CliMessages.HelpOptionOutputMarkdown());

    private static string NameOf<T>(T value)
        where T : struct, Enum => value.ToString().ToLowerInvariant();

    /// <summary>Runs a command.</summary>
    public ExitCode Run(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        // Until the arguments are read, only the environment tells the language.
        var culture = FindCulture(_environment(LanguageVariable)) ?? CultureInfo.InvariantCulture;
        var invocation = new Invocation(new Dictionary<CommandOption, string>(), culture, cancellationToken);
        try
        {
            if (arguments is [] or ["--help" or "-h" or "help", ..])
            {
                WriteHelp(culture);
                return arguments.Count == 0 ? ExitCode.ToolFailure : ExitCode.Success;
            }

            // The common options count even when the command is wrong: they tell how to say it.
            arguments = arguments[0] == "--version" ? ["version", .. arguments.Skip(1)] : arguments;
            var command = _commands.FirstOrDefault(command => arguments.Take(command.Words).SequenceEqual(command.Name.Split(' ')));
            var typed = _commands.Any(other => other.Words > 1 && other.Name.Split(' ')[0] == arguments[0]) ? string.Join(' ', arguments.Take(2)) : arguments[0];
            var common = CommonOptionsOf(command);
            var values = CommandArguments.Read([.. arguments.Skip(command?.Words ?? 1)], [.. command?.Options ?? [], .. common], out var problem);
            if (values.TryGetValue(Locale, out var tag))
            {
                culture = FindCulture(tag) ?? culture;
                problem ??= FindCulture(tag) is null ? CliMessages.UsageValue(Locale.Name, tag) : null;
            }

            var format = ReadChoice(common[0], OutputFormat.Text);
            var verbosity = ReadChoice(Verbose, Verbosity.Normal);
            invocation = new(values, culture, cancellationToken) { Format = format, Verbosity = verbosity };
            problem = command is null ? typed.Any(character => character is '=' or ':') ? CliMessages.UsageArgument() : CliMessages.UsageCommand(typed) : problem;
            if (problem is null && values.ContainsKey(Help))
            {
                WriteHelp(culture, command);
                return ExitCode.Success;
            }

            problem ??= command!.Required.FirstOrDefault(option => !values.ContainsKey(option)) is { } missing ? CliMessages.UsageMissing(missing.Name) : null;
            if (problem is not null)
            {
                return Finish(invocation, ExitCode.ToolFailure, [new(WrongArguments, null, CliMessages.PGDT0004(problem))]);
            }

            var result = command!.Run(invocation, out var diagnostics);
            return Finish(invocation, result, diagnostics);

            T ReadChoice<T>(CommandOption option, T usual)
                where T : struct, Enum
            {
                if (!values.TryGetValue(option, out var text))
                {
                    return usual;
                }

                foreach (var value in Enum.GetValues<T>())
                {
                    if (NameOf(value) == text && option.Value!.Split('|').Contains(text))
                    {
                        return value;
                    }
                }

                problem ??= CliMessages.UsageValue(option.Name, text);
                return usual;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ExitCode.ToolFailure;
        }
        catch (Exception exception)
        {
            // Half a result is worse than none.
            var values = invocation.Values.Where(item => !item.Key.HasResult).ToDictionary(item => item.Key, item => item.Value);
            var failed = new Invocation(values, culture, cancellationToken) { Format = invocation.Format, Verbosity = invocation.Verbosity };
            Finish(failed, ExitCode.ToolFailure, [new(InternalError, null, CliMessages.PGDT0005(exception.Message.TrimEnd('.')))]);
            _error.WriteLine(exception.StackTrace);
            return ExitCode.ToolFailure;
        }
    }

    /// <summary>The file that a command is about, where a tool can show what has no place of its own.</summary>
    private string? SubjectOf(IReadOnlyDictionary<CommandOption, string> values) => values.Where(item => item.Key.IsSubject)
        .Select(item => Path.GetFullPath(item.Value, _currentDirectory)).FirstOrDefault(File.Exists);

    /// <summary>Writes the result, to a file or to the screen, then the Diagnostics.</summary>
    private ExitCode Finish(Invocation invocation, ExitCode code, ImmutableArray<Diagnostic> diagnostics)
    {
        var (values, culture, _) = invocation;
        var formatter = new DiagnosticFormatter(_catalog, culture);
        var result = invocation.Result;
        var text = invocation.Format switch
        {
            OutputFormat.Json => ReportRenderer.ToJson(writer =>
            {
                writer.WriteNumber("schemaVersion", JsonSchemaVersion);
                result.Json?.Invoke(writer);
                formatter.WriteJson(writer, diagnostics);
            }),
            OutputFormat.Sarif => ReportRenderer.ToJson(writer =>
                new SarifFormatter(_catalog, culture).Write(writer, diagnostics, ToolVersion, _currentDirectory, result.BaseDirectory ?? _currentDirectory, SubjectOf(values))),
            OutputFormat.Markdown => result.Markdown?.Invoke(),
            _ => result.Text?.Invoke(),
        };
        if (text is not null && values.Keys.FirstOrDefault(option => option.HasResult) is { } file)
        {
            var written = WriteFile(Encoding.UTF8.GetBytes(text), Path.GetFullPath(values[file], _currentDirectory), ref diagnostics);
            code = written == ExitCode.Success ? code : written;
        }
        else if (text is not null)
        {
            _output.Write(text);
        }

        // Always there for people, even when a program reads the result.
        var hasColors = _isErrorTerminal && !values.ContainsKey(NoColor) && string.IsNullOrEmpty(_environment("NO_COLOR")) && _environment("TERM") != "dumb";
        foreach (var diagnostic in diagnostics.Where(diagnostic => invocation.Verbosity != Verbosity.Quiet || diagnostic.Severity == DiagnosticSeverity.Error))
        {
            var line = formatter.ToMSBuild(diagnostic);
            var color = diagnostic.Severity switch
            {
                DiagnosticSeverity.Error => "31",
                DiagnosticSeverity.Warning => "33",
                _ => "36",
            };
            _error.WriteLine(hasColors ? $"\e[{color}m{line}\e[0m" : line);
        }

        return code;
    }

    /// <summary>Says what a command does, to a person. A program that reads the output gets its result only.</summary>
    private void Say(Invocation invocation, Message message, Verbosity from = Verbosity.Normal)
    {
        if (invocation.Verbosity >= from)
        {
            WriterFor(invocation).WriteLine(_catalog.Render(message, invocation.Culture));
        }
    }

    private TextWriter WriterFor(Invocation invocation) => invocation.Format == OutputFormat.Text ? _output : _error;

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

        invocation.Result.BaseDirectory = manifest.Directory;
        var project = manifest.Load(ElementKinds.All, problems, cancellationToken);
        var result = project.Compilation.GetResult(cancellationToken);
        problems.AddRange(result.Diagnostics);
        diagnostics = problems.ToImmutable(manifest.Options.Diagnostics);
        return diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            ? ExitCode.ProjectErrors
            : WritePackage(invocation, project.ToPackage(result), manifest.OutputPath, ref diagnostics);
    }

    private ExitCode Extract(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics)
    {
        var (values, _, cancellationToken) = invocation;
        var problems = new DiagnosticBag();

        // Reading everything is not what the user asked for.
        if (FindEmptyNames(values) is { } wrong)
        {
            diagnostics = [wrong];
            return ExitCode.ToolFailure;
        }

        if (!TryReadPasswords(invocation, problems, 1, out var passwords))
        {
            diagnostics = problems.ToImmutable();
            return ExitCode.ToolFailure;
        }

        var options = new DatabaseReadOptions(Names(values, Schemas), Names(values, ExcludedSchemas));
        var snapshot = ReadAsync().GetAwaiter().GetResult();
        diagnostics = problems.ToImmutable();
        if (snapshot is null)
        {
            return ExitCode.ToolFailure;
        }

        var path = Path.GetFullPath(values[Package], _currentDirectory);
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
        return WritePackage(invocation, package, path, ref diagnostics);

        async Task<DatabaseSnapshot?> ReadAsync()
        {
            await using var database = DatabaseConnection.Create(values.GetValueOrDefault(Connection), passwords[0], _environment, problems, UsesTokens(values));
            return database is null ? null : await DatabaseReader.ReadAsync(database, ElementKinds.All, options, problems, cancellationToken);
        }

    }

    private static ImmutableArray<string> Names(IReadOnlyDictionary<CommandOption, string> values, CommandOption option) =>
        [.. values.GetValueOrDefault(option, "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static Diagnostic? FindEmptyNames(IReadOnlyDictionary<CommandOption, string> values) =>
        new[] { Schemas, ExcludedSchemas }.FirstOrDefault(option => values.ContainsKey(option) && Names(values, option).IsEmpty) is { } empty
            ? new(WrongArguments, null, CliMessages.PGDT0004(CliMessages.UsageValue(empty.Name, values[empty]))) : null;

    private ExitCode WritePackage(Invocation invocation, PackageContent package, string path, ref ImmutableArray<Diagnostic> diagnostics)
    {
        var code = WriteFile(PackageWriter.Write(package), path, ref diagnostics);
        if (code == ExitCode.Success)
        {
            invocation.Result.Json = writer =>
            {
                writer.WriteStartObject("package");
                writer.WriteString("path", Show(path));
                writer.WriteString("name", package.Name);
                writer.WriteString("version", package.Version);
                writer.WriteNumber("postgresVersion", package.PostgresVersion);
                if (package.ServerVersion is { } serverVersion)
                {
                    writer.WriteString("serverVersion", serverVersion);
                }

                writer.WriteEndObject();
            };
        }

        return code;
    }

    private static ExitCode WriteFile(byte[] content, string path, ref ImmutableArray<Diagnostic> diagnostics)
    {
        // A reader never sees half a file.
        var temporary = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new IOException("A root is not a file"));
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

        WriteList(CliMessages.HelpOptions(), (command?.Options ?? []).Concat(CommonOptionsOf(command)).Select(option => (option.Usage, option.Description)));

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
