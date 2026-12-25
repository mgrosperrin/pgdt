using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace PGDT.Build;

/// <summary>
/// Runs <c>pgdt compile</c> in a process of its own. The compiler writes errors as MSBuild reads them, so they reach the
/// output and the error list as they are.
/// </summary>
public sealed class CompileDatabaseProject : ToolTask
{
    // Exit codes of the host when no installed runtime can run the program: 0x80008096, of which Linux keeps one byte.
    private const int MissingRuntimeOnWindows = unchecked((int)0x80008096);
    private const int MissingRuntimeOnUnix = 0x96;

    // A Diagnostic in a script: a relative path, then a line and a column.
    private static readonly Regex ScriptPlace = new(@"^(.+?)\(\d+,\d+[^)]*\): ", RegexOptions.CultureInvariant);

    private readonly List<string> _otherLines = [];

    /// <summary>Creates the task.</summary>
    public CompileDatabaseProject()
        : base(BuildStrings.Resources)
    {
    }

    /// <summary>The build manifest.</summary>
    [Required]
    public string Manifest { get; set; } = "";

    /// <summary>The compiler: <c>PGDT.Cli.dll</c>.</summary>
    [Required]
    public string Compiler { get; set; } = "";

    /// <summary>The program <c>dotnet</c>. Empty: the first one of the <c>PATH</c>.</summary>
    public string DotNetHost { get; set; } = "";

    /// <summary>The language of the messages, as an IDE says it. Empty: the one that the compiler chooses.</summary>
    public string Language { get; set; } = "";

    /// <summary>The version of .NET that the compiler needs, for a message.</summary>
    [Required]
    public string RequiredRuntime { get; set; } = "";

    /// <inheritdoc />
    protected override string ToolName => System.IO.Path.DirectorySeparatorChar == '\\' ? "dotnet.exe" : "dotnet";

    /// <inheritdoc />
    protected override Encoding StandardErrorEncoding => Encoding.UTF8;

    /// <inheritdoc />
    protected override Encoding StandardOutputEncoding => Encoding.UTF8;

    /// <inheritdoc />
    protected override string GenerateFullPathToTool() =>
        DotNetHost.Length > 0 ? DotNetHost : FindInPath() ?? "";

    /// <inheritdoc />
    protected override bool ValidateParameters()
    {
        var host = GenerateFullPathToTool();
        if (File.Exists(host))
        {
            return base.ValidateParameters();
        }

        Log.LogErrorWithCodeFromResources(BuildStrings.NoHost, RequiredRuntime);
        return false;
    }

    /// <summary>Whether Diagnostics have complete paths, as VS Code asks with the property of the same name. MSBuild gives them from the project.</summary>
    public bool GenerateFullPaths { get; set; }

    /// <inheritdoc />
    protected override string GenerateCommandLineCommands()
    {
        var commandLine = new CommandLineBuilder();
        commandLine.AppendSwitch("exec");
        commandLine.AppendFileNameIfNotNull(Compiler);
        commandLine.AppendSwitch("compile");
        commandLine.AppendSwitch("--manifest");
        commandLine.AppendFileNameIfNotNull(Manifest);
        if (Language.Length > 0)
        {
            commandLine.AppendSwitch("--locale");
            commandLine.AppendFileNameIfNotNull(Language);
        }

        return commandLine.ToString();
    }

    /// <inheritdoc />
    protected override void LogEventsFromTextOutput(string singleLine, MessageImportance messageImportance)
    {
        // What is not a Diagnostic can be the host that says, in many lines, that a runtime is missing.
        if (GenerateFullPaths && singleLine is not null && ScriptPlace.Match(singleLine) is { Success: true } place)
        {
            singleLine = System.IO.Path.GetFullPath(place.Groups[1].Value) + singleLine.Substring(place.Groups[1].Length);
        }

        if (singleLine is not null && !Log.LogMessageFromText(singleLine, MessageImportance.Low))
        {
            _otherLines.Add(singleLine);
        }
    }

    /// <inheritdoc />
    protected override bool HandleTaskExecutionErrors()
    {
        if (ExitCode is MissingRuntimeOnWindows or MissingRuntimeOnUnix && !Log.HasLoggedErrors)
        {
            Log.LogErrorWithCodeFromResources(BuildStrings.NoRuntime, RequiredRuntime, GenerateFullPathToTool());
            return false;
        }

        foreach (var line in _otherLines.Where(line => line.Length > 0))
        {
            Log.LogMessage(MessageImportance.High, "{0}", line);
        }

        return Log.HasLoggedErrors ? false : base.HandleTaskExecutionErrors();
    }

    private string? FindInPath() => (Environment.GetEnvironmentVariable("PATH") ?? "")
        .Split([System.IO.Path.PathSeparator], StringSplitOptions.RemoveEmptyEntries)
        .Select(directory => System.IO.Path.Combine(directory.Trim(), ToolName))
        .FirstOrDefault(File.Exists);
}
