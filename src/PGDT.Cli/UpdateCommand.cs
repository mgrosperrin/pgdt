using System.Collections.Immutable;
using System.Text;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Options;
using PGDT.Elements;
using PGDT.Import;

namespace PGDT.Cli;

/// <summary><c>pgdt update-project</c>.</summary>
internal sealed partial class CommandLineTool
{
    /// <summary>PGDT0033: changes that would break the project.</summary>
    public static readonly DiagnosticDescriptor BrokenUpdate = new("PGDT0033", DiagnosticSeverity.Error);

    /// <summary>PGDT0034: something that the scripts still do not say.</summary>
    public static readonly DiagnosticDescriptor UnfinishedUpdate = new("PGDT0034", DiagnosticSeverity.Warning);

    /// <summary>PGDT0035: a script that no build reads.</summary>
    public static readonly DiagnosticDescriptor UnlistedScript = new("PGDT0035", DiagnosticSeverity.Warning);

    private static readonly CommandOption PreviewOnly = new("--dry-run", null, CliMessages.HelpOptionPreviewOnly());

    private ExitCode UpdateProject(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics)
    {
        var problems = new DiagnosticBag();
        var code = ReadOptions(invocation.Values, OptionSet.Default, problems) is { } options && ReadSelection(invocation.Values, problems) is { } selection
            ? UpdateAsync(invocation, options, selection, problems).GetAwaiter().GetResult()
            : ExitCode.ToolFailure;
        diagnostics = problems.ToImmutable();
        return code;
    }

    private async Task<ExitCode> UpdateAsync(Invocation invocation, OptionSet options, DifferenceSelection selection, DiagnosticBag problems)
    {
        var (values, culture, cancellationToken) = invocation;
        var loader = CreateLoader(invocation, problems);
        if (!TryReadPasswords(invocation, problems, loader.IsDatabase(values[Source]) ? 1 : 0, out var passwords))
        {
            return ExitCode.ToolFailure;
        }

        if (!TryReadProject(invocation, problems, out var manifest, out var failure))
        {
            return failure;
        }

        var found = new DiagnosticBag();
        var project = manifest.Load(ElementKinds.All, found, cancellationToken: cancellationToken).Compilation;
        found.AddRange(project.GetResult(cancellationToken).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        if (found.ToImmutable().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            problems.AddRange(found.ToImmutable(manifest.Options.Diagnostics));
            return ExitCode.ProjectErrors;
        }

        await using var source = await loader.LoadAsync(values[Source], passwords.FirstOrDefault());
        if (source is null)
        {
            return loader.HasProjectErrors ? ExitCode.ProjectErrors : ExitCode.ToolFailure;
        }

        var version = manifest.Options.PostgresVersion;
        var comparison = ModelComparer.Compare(ElementKinds.All, source.Model, project.GetResult(cancellationToken).Model, options, isSourceDatabase: source.Database is not null);
        var selected = selection.Apply(ElementKinds.All, comparison, version);
        problems.AddRange(comparison.Problems);
        problems.AddRange(selected.Diagnostics);
        if (selected.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            return ExitCode.ToolFailure;
        }

        var update = ProjectUpdater.Update(project, selected.Comparison.Context.Source, source.Database is not null, options, version, path => Path.Exists(Path.GetFullPath(path, manifest.Directory)), cancellationToken);
        if (update.Project.GetResult(cancellationToken).Diagnostics.FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) is { } error)
        {
            problems.Add(new(BrokenUpdate, null, CliMessages.PGDT0033(error.Message)));
            return ExitCode.ProjectErrors;
        }

        // What nobody chose still differs, and that is right. Anything else must not, even if nobody chose it.
        var expected = comparison.Differences.Select(item => item.Difference.Id).Except(selected.Comparison.Differences.Select(item => item.Difference.Id)).ToHashSet();
        problems.AddRange(update.Left.Select(item => item.Difference.Id).Where(id => !expected.Contains(id)).Select(id => new Diagnostic(UnfinishedUpdate, null, CliMessages.PGDT0034(id))));
        List<(string Path, FileUpdateKind Kind, string Text)> files = [.. update.Files.Select(file => (Path.GetFullPath(file.Path, manifest.Directory), file.Kind, file.Text))];
        var isApplied = false;
        invocation.Result.Json = writer =>
        {
            writer.WriteStartArray("files");
            foreach (var (path, kind, _) in files)
            {
                writer.WriteStartObject();
                writer.WriteString("path", Show(path));
                writer.WriteString("change", kind switch { FileUpdateKind.Create => "create", FileUpdateKind.Alter => "alter", _ => "delete" });
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            new ReportRenderer(_catalog, culture).WriteSelection(writer, selection.IsAll ? null : selected);
            writer.WriteBoolean("applied", isApplied);
        };
        if (files.Count == 0)
        {
            Say(invocation, CliMessages.UpdateNothing());
            return ExitCode.Success;
        }

        var isAsked = !values.ContainsKey(Yes) && !values.ContainsKey(PreviewOnly);
        foreach (var (path, kind, _) in files)
        {
            Say(invocation, kind switch
            {
                FileUpdateKind.Create => CliMessages.UpdateCreate(Show(path)),
                FileUpdateKind.Alter => CliMessages.UpdateAlter(Show(path)),
                _ => CliMessages.UpdateDelete(Show(path)),
            }, isAsked ? Verbosity.Quiet : Verbosity.Normal);
        }

        if (values.ContainsKey(PreviewOnly))
        {
            return ExitCode.Success;
        }

        if (isAsked)
        {
            Say(invocation, CliMessages.UpdateConfirm(files.Count), Verbosity.Quiet);
            var answer = _input.ReadLine();
            if (answer?.Trim() is not ("y" or "Y"))
            {
                Say(invocation, CliMessages.RefactorUnchanged());

                // Nobody is there to answer: a script must not believe that it is done.
                return answer is null ? ExitCode.ToolFailure : ExitCode.Success;
            }
        }

        if (!TryWrite(files, problems))
        {
            return ExitCode.ToolFailure;
        }

        isApplied = true;
        if (files.Any(file => file.Kind == FileUpdateKind.Create))
        {
            // A project can list its scripts one by one, and then it does not see the new ones.
            var built = TryReadProject(invocation, problems, out var updated, out failure) ? updated.ScriptPaths.Select(path => Path.GetFullPath(path, updated.Directory)).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
            problems.AddRange(files.Where(file => file.Kind == FileUpdateKind.Create && built?.Contains(file.Path) == false).Select(file => new Diagnostic(UnlistedScript, null, CliMessages.PGDT0035(Show(file.Path)))));
        }

        return ExitCode.Success;
    }

    /// <summary>Writes and deletes files, all or none.</summary>
    private bool TryWrite(List<(string Path, FileUpdateKind Kind, string Text)> files, DiagnosticBag problems)
    {
        List<(string Path, byte[] Content)> deleted = [];
        try
        {
            foreach (var (path, _, _) in files.Where(file => file.Kind == FileUpdateKind.Delete))
            {
                try
                {
                    var content = File.ReadAllBytes(path);
                    File.Delete(path);
                    deleted.Add((path, content));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    problems.Add(new(UnwritableOutput, null, CliMessages.PGDT0006(Show(path))));
                    return false;
                }
            }

            ImmutableArray<Diagnostic> failures = [];
            var isWritten = WriteFiles([.. files.Where(file => file.Kind != FileUpdateKind.Delete)
                .Select(file => (file.Path, (byte[])[.. file.Kind == FileUpdateKind.Alter && HasByteOrderMark(file.Path) ? [0xEF, 0xBB, 0xBF] : Array.Empty<byte>(), .. Encoding.UTF8.GetBytes(file.Text)]))], ref failures) == ExitCode.Success;
            problems.AddRange(failures);
            if (isWritten)
            {
                deleted.Clear();
            }

            return isWritten;
        }
        finally
        {
            foreach (var (path, content) in deleted)
            {
                File.WriteAllBytes(path, content);
            }
        }
    }
}
