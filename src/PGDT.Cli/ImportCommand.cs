using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using PGDT.Catalogs;
using PGDT.Comparison;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Database;
using PGDT.Elements;
using PGDT.Elements.Extensions;
using PGDT.Elements.Security;
using PGDT.Import;
using PGDT.Text;

namespace PGDT.Cli;

/// <summary><c>pgdt import</c>.</summary>
internal sealed partial class CommandLineTool
{
    private const string ReportName = "import-report.md";

    /// <summary>PGDT0031: a folder that has files.</summary>
    public static readonly DiagnosticDescriptor UsedFolder = new("PGDT0031", DiagnosticSeverity.Error);

    /// <summary>PGDT0032: something that the scripts do not say as the database does.</summary>
    public static readonly DiagnosticDescriptor NotImported = new("PGDT0032", DiagnosticSeverity.Warning);

    // Some are only wrong in a project file, or on Windows.
    private static readonly SearchValues<char> NotInFileNames = SearchValues.Create("/\\:*?\"<>|%;$@()'\r\n\t");

    private static readonly CommandOption Folder = new("--output-directory", "<path>", CliMessages.HelpOptionOutputDirectory());
    private static readonly CommandOption ProjectName = new("--name", "<name>", CliMessages.HelpOptionName());

    private static readonly ImmutableArray<(string Name, ImportLayout Layout)> Layouts =
        [("by-schema-kind", ImportLayout.BySchemaKind), ("by-kind", ImportLayout.ByKind), ("by-schema", ImportLayout.BySchema)];

    private static readonly CommandOption Layout = new("--layout", string.Join('|', Layouts.Select(item => item.Name)), CliMessages.HelpOptionLayout());

    // What another server often has in another way.
    private static readonly ImmutableArray<(OptionDefinition<bool> Definition, CommandOption Option)> ImportIgnores =
        [.. new[] { PrivilegeFacet.IgnoreOwner, PrivilegeFacet.IgnorePrivileges }.Select(option => (option, new CommandOption(option.FlagName, "true|false", option.Description) { ImpliedValue = "true" }))];

    private static readonly ImmutableArray<CommandOption> ImportFlags = [.. ImportIgnores.Select(item => item.Option)];

    private ExitCode Import(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics)
    {
        var problems = new DiagnosticBag();
        var result = ImportAsync(invocation, problems).GetAwaiter().GetResult();
        diagnostics = problems.ToImmutable();
        if (result is not var (files, code))
        {
            return ExitCode.ToolFailure;
        }

        var project = files[0].Path;
        if (WriteFiles(files, ref diagnostics) is var written && written != ExitCode.Success)
        {
            return written;
        }

        var reported = diagnostics;
        Say(invocation, CliMessages.ImportDone(Show(project), files.Count(file => file.Path.EndsWith(".sql", StringComparison.Ordinal))));
        invocation.Result.BaseDirectory = Path.GetDirectoryName(project);
        invocation.Result.Json = writer =>
        {
            writer.WriteString("project", Show(project));
            writer.WriteString("report", Show(Path.Combine(Path.GetDirectoryName(project)!, ReportName)));
            writer.WriteStartArray("files");
            foreach (var (path, _) in files)
            {
                writer.WriteStartObject();
                writer.WriteString("path", Show(path));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("unsupported");
            foreach (var diagnostic in reported.Where(IsMissing))
            {
                writer.WriteStartObject();
                if (diagnostic.Descriptor == NotImported)
                {
                    writer.WriteString("element", diagnostic.Message.Arguments[0].Value.ToString());
                }

                writer.WriteString("code", diagnostic.Code);
                new ReportRenderer(_catalog, invocation.Culture).WriteMessage(writer, diagnostic.Message);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        };
        return code;
    }

    private static bool IsMissing(Diagnostic diagnostic) => diagnostic.Severity != DiagnosticSeverity.Info;

    /// <summary>Reads the database and makes the files, the project first.</summary>
    /// <returns><see langword="null"/> after a Diagnostic.</returns>
    private async Task<(IReadOnlyList<(string Path, byte[] Content)> Files, ExitCode Code)?> ImportAsync(Invocation invocation, DiagnosticBag problems)
    {
        var (values, culture, cancellationToken) = invocation;
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(values[Folder], _currentDirectory));
        var name = values.GetValueOrDefault(ProjectName, Path.GetFileName(folder));
        var layout = Layouts.FirstOrDefault(item => item.Name == values.GetValueOrDefault(Layout, Layouts[0].Name));
        var ignored = new List<ElementProperty>();
        foreach (var (definition, option) in ImportIgnores)
        {
            var text = values.GetValueOrDefault(option, "false");
            if (text is not ("true" or "false"))
            {
                problems.Add(new(WrongArguments, null, CliMessages.PGDT0004(CliMessages.UsageValue(option.Name, text))));
                return null;
            }

            ignored.AddRange(text == "true" ? definition.IgnoredProperties : []);
        }

        var wrong = FindEmptyNames(values)
            ?? (layout.Name is null ? new(WrongArguments, null, CliMessages.PGDT0004(CliMessages.UsageValue(Layout.Name, values[Layout])))
            : name.Length == 0 || name.StartsWith('.') || name.AsSpan().ContainsAny(NotInFileNames) ? new(WrongArguments, null, CliMessages.PGDT0004(CliMessages.UsageValue(ProjectName.Name, name)))
            : File.Exists(folder) || (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any(entry => Path.GetFileName(entry) != ".git")) ? new Diagnostic(UsedFolder, null, CliMessages.PGDT0031(Show(folder)))
            : null);
        if (wrong is not null)
        {
            problems.Add(wrong);
            return null;
        }

        if (!TryReadPasswords(invocation, problems, 1, out var passwords))
        {
            return null;
        }

        await using var database = DatabaseConnection.Create(values.GetValueOrDefault(Connection), passwords[0], _environment, problems, UsesTokens(values));
        if (database is null || await DatabaseReader.ReadAsync(database, ElementKinds.All, new(Names(values, Schemas), Names(values, ExcludedSchemas)), problems, cancellationToken) is not { } snapshot)
        {
            return null;
        }

        var packs = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        if (!await ReadPacksAsync(database, snapshot, packs, problems, cancellationToken))
        {
            return null;
        }

        var imported = ProjectWriter.Write(snapshot.Model, new(name, snapshot.PostgresVersion, ToolVersion)
        {
            Layout = layout.Layout,
            Ignored = [.. ignored],
            Packs = packs.Keys.ToImmutableSortedDictionary(extension => extension, extension => $"packs/{extension}.json", StringComparer.Ordinal),
        });
        var code = Check(imported, snapshot, packs, ignored, problems, cancellationToken);
        var files = new List<(string Path, byte[] Content)> { (Path.Combine(folder, imported.ProjectFile), Encoding.UTF8.GetBytes(imported.ProjectText)) };
        files.AddRange(imported.Scripts.Select(script => (Path.Combine([folder, .. script.Key.Split('/')]), Encoding.UTF8.GetBytes(script.Value))));
        files.AddRange(packs.Select(pack => (Path.Combine(folder, "packs", $"{pack.Key}.json"), pack.Value)));
        files.Add((Path.Combine(folder, ReportName), Encoding.UTF8.GetBytes(ReportOf(database.Description, snapshot.Model, problems.ToImmutable(), culture))));
        return (files, code);
    }

    /// <summary>Describes the extensions that PGDT does not know, so that the project can use them.</summary>
    private static async Task<bool> ReadPacksAsync(DatabaseConnection database, DatabaseSnapshot snapshot, SortedDictionary<string, byte[]> packs, DiagnosticBag problems, CancellationToken cancellationToken)
    {
        var unknown = snapshot.Model.OfKind(ExtensionKind.KindId).Select(element => element.Id.Name.Name).Except(CatalogPacks.Extensions(snapshot.PostgresVersion)).ToList();
        if (unknown.Count == 0)
        {
            return true;
        }

        await using var connection = await database.OpenAsync(problems, cancellationToken);
        if (connection is null)
        {
            return false;
        }

        try
        {
            foreach (var extension in unknown)
            {
                using var stream = new MemoryStream();
                CatalogPackFormat.Write(await CatalogPackExtractor.ExtractExtensionAsync(connection, extension, cancellationToken), stream);
                packs.Add(extension, stream.ToArray());
            }

            return true;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && DatabaseConnection.IsFailure(exception))
        {
            problems.Add(database.Failure(exception));
            return false;
        }
    }

    /// <summary>Compiles the project and compares it with the database, so that nothing is lost without a word.</summary>
    private static ExitCode Check(ImportedProject imported, DatabaseSnapshot snapshot, SortedDictionary<string, byte[]> packs, List<ElementProperty> ignored, DiagnosticBag problems, CancellationToken cancellationToken)
    {
        var version = snapshot.PostgresVersion;
        var extensions = imported.Extensions.Select(name => packs.TryGetValue(name, out var pack) ? ReferencedExtension.Read(pack) : ReferencedExtension.BuiltIn(version, name)).OfType<ReferencedExtension>();
        var project = ProjectCompilation.Create(ElementKinds.All, new ProjectOptions { PostgresVersion = version, Roles = [.. imported.Roles] }, extensions)
            .WithAddedFiles(imported.Scripts.Select(script => KeyValuePair.Create(script.Key, SourceText.From(script.Value)))).GetResult(cancellationToken);
        problems.AddRange(project.Diagnostics.Where(diagnostic => diagnostic.Severity != DiagnosticSeverity.Info));
        if (project.HasErrors)
        {
            return ExitCode.ProjectErrors;
        }

        var options = ImportIgnores.Where(item => item.Definition.IgnoredProperties.Any(ignored.Contains)).Aggregate(OptionSet.Default, (all, item) => all.With(item.Definition, true));
        problems.AddRange(ModelComparer.Compare(ElementKinds.All, snapshot.Model, project.Model, options, isSourceDatabase: true).Differences
            .SelectMany(item => WhatDiffers(item.Difference)).Select(element => new Diagnostic(NotImported, null, CliMessages.PGDT0032(element))));
        return ExitCode.Success;
    }

    /// <summary>The elements themselves: a table whose constraint differs has nothing wrong of its own.</summary>
    private static IEnumerable<ElementId> WhatDiffers(Difference difference)
    {
        var children = difference.Children.SelectMany(WhatDiffers);
        return difference.Kind == DifferenceKind.Alter && difference.Properties.IsEmpty && !difference.Children.IsEmpty ? children : children.Prepend(difference.Id);
    }

    private string ReportOf(string database, Model model, ImmutableArray<Diagnostic> problems, CultureInfo culture)
    {
        var text = new StringBuilder($"# {Text(CliMessages.ImportReportTitle(database))}\n\n## {Text(CliMessages.ImportReportWritten())}\n\n");
        foreach (var kind in model.Elements.Where(element => element.IsDeployed).GroupBy(element => element.Id.Kind).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"- {Text(CliMessages.ImportReportKind(ElementKinds.All.Get(kind.Key).DisplayName, kind.Count()))}\n");
        }

        text.Append(CultureInfo.InvariantCulture, $"\n## {Text(CliMessages.ImportReportMissing())}\n\n");
        var missing = problems.Where(IsMissing).ToList();
        text.Append(CultureInfo.InvariantCulture, $"{Text(missing.Count == 0 ? CliMessages.ImportReportNothing() : CliMessages.ImportReportCheck())}\n");
        text.Append(missing.Count > 0 ? "\n" : "");
        foreach (var diagnostic in missing)
        {
            text.Append(CultureInfo.InvariantCulture, $"- {diagnostic.Code}{(diagnostic.Location is { } place ? $" {place.Path}" : "")}: {Text(diagnostic.Message)}\n");
        }

        return text.ToString();

        // A name can have signs that Markdown reads.
        string Text(Message message) => new ReportRenderer(_catalog, culture).Escape(message);
    }
}
