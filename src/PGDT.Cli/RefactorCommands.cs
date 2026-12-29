using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Refactoring;
using PGDT.Elements;
using PGDT.Refactoring;
using PGDT.Text;

namespace PGDT.Cli;

/// <summary>The commands that change names and the files that remember them.</summary>
internal sealed partial class CommandLineTool
{
    /// <summary>PGDT0023: a project that cannot be used.</summary>
    public static readonly DiagnosticDescriptor UnusableProject = new("PGDT0023", DiagnosticSeverity.Error);

    /// <summary>PGDT0024: new names in a file that the project does not have.</summary>
    public static readonly DiagnosticDescriptor UnlistedLog = new("PGDT0024", DiagnosticSeverity.Error);

    private const string LogExtension = ".refactorlog.json";

    private static readonly CommandOption Project = new("--project", "<path>", CliMessages.HelpOptionProject()) { IsSubject = true };
    private static readonly CommandOption RenamedElement = new("--element", "<name>", CliMessages.HelpOptionElement());
    private static readonly CommandOption NewName = new("--to", "<name>", CliMessages.HelpOptionTo());
    private static readonly CommandOption NoPropagate = new("--no-propagate", null, CliMessages.HelpOptionNoPropagate());
    private static readonly CommandOption Log = new("--log", "<path>", CliMessages.HelpOptionLog());
    private static readonly CommandOption Before = new("--before", "<yyyy-MM-dd>", CliMessages.HelpOptionBefore());
    private static readonly CommandOption All = new("--all", null, CliMessages.HelpOptionAll());
    private static readonly CommandOption Yes = new("--yes", null, CliMessages.HelpOptionYes());

    private static ImmutableArray<Command> CreateRefactorCommands(CommandLineTool tool) =>
    [
        new("refactor rename", CliMessages.HelpCommandRefactorRename(), [Project, RenamedElement, NewName, NoPropagate, Log], [Project, RenamedElement, NewName], tool.Rename),
        new("refactor list", CliMessages.HelpCommandRefactorList(), [Project], [Project], tool.ListRenames),
        new("refactor prune", CliMessages.HelpCommandRefactorPrune(), [Project, Before, All, Yes], [Project], tool.PruneRenames),
    ];

    private ExitCode Rename(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics)
    {
        var values = invocation.Values;
        var problems = new DiagnosticBag();
        if (!TryReadProject(invocation, problems, out var manifest, out var failure))
        {
            diagnostics = problems.ToImmutable();
            return failure;
        }

        var log = FindLog(manifest, values.GetValueOrDefault(Log));
        var project = manifest.Load(ElementKinds.All, problems, log, invocation.CancellationToken);
        if (problems.ToImmutable().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            diagnostics = problems.ToImmutable(manifest.Options.Diagnostics);
            return ExitCode.ProjectErrors;
        }

        var isPropagated = !values.ContainsKey(NoPropagate);
        var result = project.Compilation.GetResult(invocation.CancellationToken);
        var wrong = log is null ? CliMessages.UsageLog() : null;
        var (from, to) = wrong is null ? ReadRename(result.Model, manifest, values[RenamedElement], values[NewName], canBeDone: !isPropagated, out wrong) : default;
        wrong ??= isPropagated ? null : RenameEngine.FindProblem(to!);
        if (wrong is not null)
        {
            diagnostics = [new(WrongArguments, null, CliMessages.PGDT0004(wrong))];
            return ExitCode.ToolFailure;
        }

        // A build finds the files of a project folder, but nothing completes the file that a person writes.
        var isListed = IsListed(manifest, log!);
        if (!isListed && (!IsBuilt(values[Project]) || !IsInside(manifest.Directory, log!)))
        {
            diagnostics = [NotListed(log!)];
            return ExitCode.ToolFailure;
        }

        if (isPropagated)
        {
            problems.AddRange(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        }

        var rename = isPropagated
            ? RenameEngine.Rename(ElementKinds.All, project.Compilation, from!, to!, OtherScripts(), invocation.CancellationToken)
            : new([], [(from!, to!)], []);
        problems.AddRange(rename.Diagnostics);
        diagnostics = problems.ToImmutable();
        if (rename.HasErrors)
        {
            return ExitCode.ProjectErrors;
        }

        var existing = Refactorlog.Empty;
        if (File.Exists(log) && (!SourceFile.TryReadBytes(log, Show(log), out var bytes, problems) || (existing = Refactorlog.Read(bytes, Show(log), problems)!) is null))
        {
            diagnostics = problems.ToImmutable();
            return ExitCode.ToolFailure;
        }

        // The operations of one command have the same time: their order in the file is the one to follow.
        var operations = rename.Renames.Select(item => RefactorOperation.Create(item.From, item.To, TimeProvider.System)).ToList();
        operations = [.. operations.Select(operation => operation with { Time = operations[0].Time })];
        List<(string Path, byte[] Content)> files = [(log!, Refactorlog.Merge([existing, Refactorlog.Create(operations)]).Write())];
        var changes = rename.Edits.GroupBy(edit => edit.Path).ToList();
        foreach (var file in changes)
        {
            var text = rename.Apply(file.Key, project.Compilation.GetText(file.Key)!.Text);
            var path = Path.GetFullPath(file.Key, manifest.Directory);
            files.Add((path, [.. HasByteOrderMark(path) ? [0xEF, 0xBB, 0xBF] : Array.Empty<byte>(), .. System.Text.Encoding.UTF8.GetBytes(text)]));
        }

        if (WriteFiles(files, ref diagnostics) is var written && written != ExitCode.Success)
        {
            return written;
        }

        List<(string Path, int Count)> changed = [.. changes.Select(file => (Show(Path.GetFullPath(file.Key, manifest.Directory)), file.Count()))];
        invocation.Result.Text = () => string.Concat(changed.Select(file => CliMessages.RefactorChanged(file.Path, file.Count)).Append(CliMessages.RefactorRecorded(Show(log!)))
            .Select(line => _catalog.Render(line, invocation.Culture) + "\n")) + ToText(operations);
        invocation.Result.Json = writer =>
        {
            WriteJson(writer, operations);
            writer.WriteString("refactorlog", Show(log!));
            writer.WriteStartArray("files");
            foreach (var (path, count) in changed)
            {
                writer.WriteStartObject();
                writer.WriteString("path", path);
                writer.WriteNumber("changes", count);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        };
        if (!isListed && TryReadProject(invocation, problems, out manifest, out _) && !IsListed(manifest, log!))
        {
            diagnostics = [.. diagnostics, NotListed(log!)];
            return ExitCode.ToolFailure;
        }

        return ExitCode.Success;

        Diagnostic NotListed(string path) => new(UnlistedLog, null, CliMessages.PGDT0024(Show(path)));

        static bool IsInside(string directory, string path) => Path.GetRelativePath(directory, path) is var relative && !Path.IsPathRooted(relative) && relative.Split('/', '\\')[0] != "..";

        IEnumerable<KeyValuePair<string, SourceText>> OtherScripts() =>
            project.PreDeploymentScripts.Concat(project.PostDeploymentScripts).Select(file => KeyValuePair.Create(file.Path, SourceText.FromBytes(file.Content.Span)));

        static bool HasByteOrderMark(string path)
        {
            using var stream = File.OpenRead(path);
            return stream.ReadByte() == 0xEF && stream.ReadByte() == 0xBB && stream.ReadByte() == 0xBF;
        }
    }

    private ExitCode ListRenames(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics)
    {
        var problems = new DiagnosticBag();
        var logs = ReadLogs(invocation, problems, out var failure);
        diagnostics = problems.ToImmutable();
        if (logs is null)
        {
            return failure;
        }

        var operations = Refactorlog.Merge(logs.Values).Operations;
        (invocation.Result.Text, invocation.Result.Json) = (() => ToText(operations), writer => WriteJson(writer, operations));
        return ExitCode.Success;
    }

    private ExitCode PruneRenames(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics)
    {
        var values = invocation.Values;
        var limit = DateTimeOffset.MaxValue;
        var wrong = values.ContainsKey(Before) == values.ContainsKey(All) ? CliMessages.UsagePrune()
            : values.TryGetValue(Before, out var date) && !DateTimeOffset.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out limit)
                ? CliMessages.UsageValue(Before.Name, date)
                : null;
        if (wrong is not null)
        {
            diagnostics = [new(WrongArguments, null, CliMessages.PGDT0004(wrong))];
            return ExitCode.ToolFailure;
        }

        var problems = new DiagnosticBag();
        var logs = ReadLogs(invocation, problems, out var failure);
        diagnostics = problems.ToImmutable();
        if (logs is null)
        {
            return failure;
        }

        // An operation that this version does not know would go away with the file that it is in.
        if (diagnostics.Any(diagnostic => diagnostic.Descriptor == Refactorlog.UnknownOperation))
        {
            return ExitCode.ToolFailure;
        }

        var removed = Refactorlog.Merge(logs.Values).Operations.Where(operation => operation.Time < limit).ToList();
        var isRemoved = false;
        invocation.Result.Json = writer =>
        {
            WriteJson(writer, removed);
            writer.WriteBoolean("removed", isRemoved);
        };
        if (removed.Count == 0)
        {
            Say(invocation, CliMessages.RefactorNothing());
            return ExitCode.Success;
        }

        if (!values.ContainsKey(Yes) || invocation.Verbosity != Verbosity.Quiet)
        {
            WriterFor(invocation).Write(ToText(removed));
        }

        if (!values.ContainsKey(Yes))
        {
            Say(invocation, CliMessages.RefactorConfirm(removed.Count), Verbosity.Quiet);
            var answer = _input.ReadLine();
            if (answer?.Trim() is not ("y" or "Y"))
            {
                Say(invocation, CliMessages.RefactorUnchanged());

                // Nobody is there to answer: a script must not believe that it is done.
                return answer is null ? ExitCode.ToolFailure : ExitCode.Success;
            }
        }

        var ids = removed.Select(operation => operation.Id).ToHashSet();
        var files = logs.Where(log => log.Value.Operations.Any(operation => ids.Contains(operation.Id)))
            .Select(log => (log.Key, Refactorlog.Create(log.Value.Operations.Where(operation => !ids.Contains(operation.Id))).Write())).ToList();
        if (WriteFiles(files, ref diagnostics) is var written && written != ExitCode.Success)
        {
            return written;
        }

        isRemoved = true;
        Say(invocation, CliMessages.RefactorRemoved(removed.Count));
        return ExitCode.Success;
    }

    /// <summary>Data, the same in all languages.</summary>
    private static string ToText(IEnumerable<RefactorOperation> operations) =>
        string.Concat(operations.Select(operation => $"  {TimeOf(operation)} {operation.From} -> {operation.To.ToDisplay()}\n"));

    private static string TimeOf(RefactorOperation operation) => operation.Time.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static void WriteJson(Utf8JsonWriter writer, IEnumerable<RefactorOperation> operations)
    {
        writer.WriteStartArray("renames");
        foreach (var operation in operations)
        {
            writer.WriteStartObject();
            writer.WriteString("id", operation.Id.ToString());
            writer.WriteString("time", TimeOf(operation));
            writer.WriteString("from", operation.From.ToString());
            writer.WriteString("to", operation.To.ToString());
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    /// <summary>A path as the user would write it.</summary>
    private string Show(string path) => Path.GetRelativePath(_currentDirectory, path).Replace('\\', '/');

    private Dictionary<string, Refactorlog>? ReadLogs(Invocation invocation, DiagnosticBag problems, out ExitCode failure)
    {
        if (!TryReadProject(invocation, problems, out var manifest, out failure))
        {
            return null;
        }

        var logs = new Dictionary<string, Refactorlog>();
        foreach (var path in manifest.RefactorlogPaths.Select(path => Path.GetFullPath(path, manifest.Directory)))
        {
            if (!SourceFile.TryReadBytes(path, Show(path), out var bytes, problems) || Refactorlog.Read(bytes, Show(path), problems) is not { } log)
            {
                failure = ExitCode.ProjectErrors;
                return null;
            }

            logs[path] = log;
        }

        return logs;
    }

    /// <summary>Reads the build manifest of a project, which MSBuild writes, or the one that the user gives.</summary>
    private bool TryReadProject(Invocation invocation, DiagnosticBag problems, [NotNullWhen(true)] out BuildManifest? manifest, out ExitCode failure)
    {
        var project = invocation.Values[Project];
        var path = Path.GetFullPath(project, _currentDirectory);
        (manifest, failure) = (null, ExitCode.ToolFailure);
        Message? reason = null;
        if (!File.Exists(path))
        {
            reason = CliMessages.ProjectMissing();
        }
        else if (IsBuilt(path))
        {
            var builder = new ProjectBuilder(_environment, invocation.Culture, _error, invocation.CancellationToken);
            (var outcome, path) = builder.RunAsync(path, "PgdtWriteBuildManifest", "PgdtBuildManifest").GetAwaiter().GetResult();
            reason = outcome switch
            {
                BuildOutcome.NoDotNet => CliMessages.ProjectNoDotnet(),
                BuildOutcome.ProjectErrors => CliMessages.SideProject(),
                _ => null,
            };
            failure = outcome == BuildOutcome.ProjectErrors ? ExitCode.ProjectErrors : failure;
        }

        if (reason is not null)
        {
            problems.Add(new(UnusableProject, null, CliMessages.PGDT0023(project, reason)));
            return false;
        }

        manifest = BuildManifest.Read(path, Show(path), problems);
        invocation.Result.BaseDirectory = manifest?.Directory;
        return manifest is not null;
    }

    /// <summary>Whether MSBuild makes the manifest of a project.</summary>
    private static bool IsBuilt(string project) => !project.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    private static bool IsListed(BuildManifest manifest, string log) => manifest.RefactorlogPaths.Any(path => Path.GetFullPath(path, manifest.Directory) == log);

    /// <summary>The file to add to, or <see langword="null"/> when there are several and the user does not say which.</summary>
    private string? FindLog(BuildManifest manifest, string? asked) =>
        asked is not null ? Path.GetFullPath(asked.EndsWith(LogExtension, StringComparison.OrdinalIgnoreCase) ? asked : asked + LogExtension, _currentDirectory)
        : manifest.RefactorlogPaths switch
        {
            [] => Path.Combine(manifest.Directory, manifest.Name + LogExtension),
            [var path] => Path.GetFullPath(path, manifest.Directory),
            _ => null,
        };

    /// <summary>Finds what the user names, and the id that it gets.</summary>
    /// <param name="model">The project.</param>
    /// <param name="manifest">For the search path.</param>
    /// <param name="element">A name, with or without its kind and its schema.</param>
    /// <param name="newName">The last part of the new name, or all of it.</param>
    /// <param name="canBeDone">Whether the scripts can already have the new name.</param>
    /// <param name="problem">What is wrong.</param>
    private static (ElementId? From, ElementId? To) ReadRename(Model model, BuildManifest manifest, string element, string newName, bool canBeDone, out Message? problem)
    {
        problem = null;
        if (!QualifiedName.TryParse(newName, out var name))
        {
            problem = CliMessages.UsageValue(NewName.Name, newName);
            return default;
        }

        var ids = Find(element, out var isId);
        if (ids.Count == 0 && canBeDone && !isId && QualifiedName.TryParse(element, out var old))
        {
            // The kind comes from what has the new name now.
            ids = [.. Find(Complete(old, name).ToString(), out _).Select(id => new ElementId(id.Kind, Complete(id.Name, old), id.Signature))];
        }

        if (ids.Count != 1)
        {
            problem = ids.Count == 0 ? CliMessages.UsageElement(element) : CliMessages.UsageElementKinds(element, string.Join(", ", ids));
            return default;
        }

        var (from, to) = (ids[0], new ElementId(ids[0].Kind, Complete(ids[0].Name, name), ids[0].Signature));
        if (RefactorOperation.KindOf(from, to) is null)
        {
            problem = CliMessages.UsageTo();
        }

        return (from, to);

        // A name with fewer parts keeps the first ones of the other.
        static QualifiedName Complete(QualifiedName from, QualifiedName to) =>
            to.Parts.Length >= from.Parts.Length ? to : new([.. from.Parts[..^to.Parts.Length], .. to.Parts]);

        List<ElementId> Find(string text, out bool isId)
        {
            var named = isId = ElementId.TryParse(text, out var id) && (ElementKinds.All.FindRenamer(id.Kind) is not null || ElementKinds.All.FindPart(id.Kind) is not null);
            if (!QualifiedName.TryParse(isId ? id!.Name.ToString() : text, out var wanted))
            {
                return [];
            }

            var all = model.Elements.SelectMany(item => item.SelfAndDescendants()).SelectMany(item => (IEnumerable<ElementId>)
            [
                item.Id,
                .. ElementKinds.All.OfType<Core.Kinds.IPartRenamer>().Where(part => part is Core.Kinds.IElementKind kind && kind.Id == item.Id.Kind)
                    .SelectMany(part => part.GetPartNames(item).Select(label => new ElementId(part.PartKind, item.Id.Name.Append(label)))),
            ]).Where(item => id is null || !named || item.Kind == id.Kind).ToList();
            foreach (var candidate in manifest.Options.SearchPath.Select(schema => new QualifiedName([schema, .. wanted.Parts])).Prepend(wanted))
            {
                if (all.Where(item => item.Name.Equals(candidate)).Distinct().ToList() is { Count: > 0 } found)
                {
                    return found;
                }
            }

            return isId && canBeDone ? [id!] : [];
        }
    }

    /// <summary>Writes several files, so that a problem with one of them changes nothing.</summary>
    private static ExitCode WriteFiles(IReadOnlyList<(string Path, byte[] Content)> files, ref ImmutableArray<Diagnostic> diagnostics)
    {
        var current = "";
        try
        {
            foreach (var (path, content) in files)
            {
                current = path;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path + ".tmp", content);
                if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
                {
                    throw new UnauthorizedAccessException();
                }
            }

            foreach (var (path, _) in files)
            {
                current = path;
                File.Move(path + ".tmp", path, overwrite: true);
            }

            return ExitCode.Success;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            foreach (var (path, _) in files)
            {
                DeleteIfPossible(path + ".tmp");
            }

            diagnostics = [.. diagnostics, new(UnwritableOutput, null, CliMessages.PGDT0006(current))];
            return ExitCode.ToolFailure;
        }
    }
}
