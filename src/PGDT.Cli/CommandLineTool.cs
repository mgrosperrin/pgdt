using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements;
using PGDT.Package;

namespace PGDT.Cli;

/// <summary>What a command tells the program that started it. The numbers never change.</summary>
internal enum ExitCode
{
    /// <summary>Everything went well.</summary>
    Success = 0,

    /// <summary>The project has errors.</summary>
    ProjectErrors = 1,

    /// <summary>The command could not do its work.</summary>
    ToolFailure = 4,
}

/// <summary>
/// The commands, without the process around them. This is where Messages become text, in the language that the caller
/// chose: nothing below knows it.
/// </summary>
internal sealed class CommandLineTool(TextWriter output, TextWriter error, string currentDirectory, string? environmentLanguage)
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
    private static readonly ImmutableArray<CommandOption> CompileOptions = [Manifest, DiagnosticsFormat, Locale, Help];

    private readonly MessageCatalog _catalog = new(LoadAssemblies());

    /// <summary>Runs a command.</summary>
    public ExitCode Run(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        // Until the arguments are read, only the environment tells the language.
        var culture = FindCulture(environmentLanguage) ?? CultureInfo.InvariantCulture;
        var asJson = false;
        try
        {
            if (arguments is [] or ["--help" or "-h" or "help", ..])
            {
                WriteHelp(culture);
                return arguments.Count == 0 ? ExitCode.ToolFailure : ExitCode.Success;
            }

            var values = CommandArguments.Read(arguments, CompileOptions, out var problem);
            if (values.TryGetValue(Locale, out var tag))
            {
                culture = FindCulture(tag) ?? culture;
                problem ??= FindCulture(tag) is null ? CliMessages.UsageValue(Locale.Name, tag) : null;
            }

            var format = values.GetValueOrDefault(DiagnosticsFormat, "text");
            asJson = format == "json";
            problem ??= arguments[0] != "compile" ? CliMessages.UsageCommand(arguments[0])
                : format is not ("text" or "json") ? CliMessages.UsageValue(DiagnosticsFormat.Name, format)
                : null;
            if (problem is null && values.ContainsKey(Help))
            {
                WriteHelp(culture);
                return ExitCode.Success;
            }

            problem ??= values.ContainsKey(Manifest) ? null : CliMessages.UsageMissing(Manifest.Name);
            if (problem is not null)
            {
                Write([new(WrongArguments, null, CliMessages.PGDT0004(problem))], asJson, culture);
                return ExitCode.ToolFailure;
            }

            var result = Compile(values[Manifest], cancellationToken, out var diagnostics);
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
            error.WriteLine(exception.StackTrace);
            return ExitCode.ToolFailure;
        }
    }

    private ExitCode Compile(string path, CancellationToken cancellationToken, out ImmutableArray<Diagnostic> diagnostics)
    {
        var problems = new DiagnosticBag();
        var manifest = BuildManifest.Read(Path.GetFullPath(path, currentDirectory), path, problems);
        if (manifest is null)
        {
            diagnostics = problems.ToImmutable();
            return ExitCode.ToolFailure;
        }

        var project = manifest.Load(ElementKinds.All, problems, cancellationToken);
        var result = project.Compilation.GetResult(cancellationToken);
        problems.AddRange(result.Diagnostics);
        diagnostics = problems.ToImmutable(manifest.Options.Diagnostics);
        if (diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            return ExitCode.ProjectErrors;
        }

        // A reader never sees half a file.
        var content = PackageWriter.Write(project.ToPackage(result));
        var temporary = manifest.OutputPath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(manifest.OutputPath)!);
            File.WriteAllBytes(temporary, content);
            File.Move(temporary, manifest.OutputPath, overwrite: true);
            return ExitCode.Success;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DeleteIfPossible(temporary);
            diagnostics = [.. diagnostics, new(UnwritableOutput, null, CliMessages.PGDT0006(manifest.OutputPath))];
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
            error.Write(formatter.ToJson(diagnostics));
            return;
        }

        foreach (var diagnostic in diagnostics)
        {
            error.WriteLine(formatter.ToMSBuild(diagnostic));
        }
    }

    private void WriteHelp(CultureInfo culture)
    {
        output.WriteLine(Text(CliMessages.HelpUsage("pgdt compile --manifest <path>")));
        output.WriteLine();
        output.WriteLine(Text(CliMessages.HelpCommands()));
        output.WriteLine($"  {"compile",-32}{Text(CliMessages.HelpCommandCompile())}");
        output.WriteLine();
        output.WriteLine(Text(CliMessages.HelpOptions()));
        foreach (var option in CompileOptions)
        {
            output.WriteLine($"  {$"{option.Name} {option.Value}",-32}{Text(option.Description)}");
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
        [typeof(CommandLineTool).Assembly, typeof(ElementKinds).Assembly, typeof(ProjectCompilation).Assembly, typeof(PackageWriter).Assembly, typeof(Model).Assembly];
}
